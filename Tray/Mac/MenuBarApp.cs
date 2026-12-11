using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static DenonRemote.Tray.Mac.ObjC;

namespace DenonRemote.Tray.Mac;

/// <summary>
/// The menu-bar icon and its menu.
///
/// The receiver's controls are views inside the menu rather than menu items - a
/// switch, a slider, radio buttons - because a menu item closes the menu when it is
/// clicked and a control does not. Only the rows that should close it (Open, Quit,
/// choosing another receiver) are ordinary items.
///
/// Two ways of redrawing follow from that. When what the menu contains changes - a
/// different receiver, music starting, an input list - it is rebuilt. When only
/// values change, the controls already on screen are updated where they stand, so a
/// menu that is open does not jump and a slider being dragged is not replaced under
/// the pointer.
/// </summary>
internal static class MenuBarApp
{
    private const double Width = 260, Inset = 22;

    // Kept in fields so the garbage collector leaves them alone.
    private static readonly Callback OnAct = Act, OnSlide = Slide, OnToggle = Toggle, OnInput = PickInput,
        OnTransport = Transport, OnDrain = (_, _, _) => Drain();

    private static readonly List<Action> Actions = [];
    private static readonly ConcurrentQueue<Action> Pending = new();

    private static TrayModel _model = null!;
    private static IntPtr _app, _handler, _button, _menu, _drain;

    // The controls now in the menu, for updating in place. Zero when not shown.
    private static IntPtr _powerSwitch, _muteSwitch, _slider, _volumeLabel, _receiverItem;
    private static IntPtr _artView, _titleLabel, _artistLabel, _playButton;
    private static readonly List<IntPtr> InputButtons = [];
    private static List<ApiSource> _inputs = [];

    private static string? _shape, _icon, _artShown;
    private static DateTimeOffset _slid;

    public static void Run(TrayModel model)
    {
        _model = model;
        dlopen("/System/Library/Frameworks/AppKit.framework/AppKit", 1);
        Send(Send(Cls("NSAutoreleasePool"), Sel("alloc")), Sel("init"));

        _app = Send(Cls("NSApplication"), Sel("sharedApplication"));
        Send(_app, Sel("setActivationPolicy:"), (IntPtr)1);          // menu bar only, no Dock icon

        var cls = objc_allocateClassPair(Cls("NSObject"), "DenonRemoteTrayHandler", 0);
        void Method(string selector, Callback callback) =>
            class_addMethod(cls, Sel(selector), Marshal.GetFunctionPointerForDelegate(callback), "v@:@");
        Method("act:", OnAct);
        Method("slide:", OnSlide);
        Method("toggle:", OnToggle);
        Method("input:", OnInput);
        Method("transport:", OnTransport);
        Method("drain:", OnDrain);
        objc_registerClassPair(cls);
        _handler = Send(Send(cls, Sel("alloc")), Sel("init"));
        _drain = Sel("drain:");

        var bar = Send(Cls("NSStatusBar"), Sel("systemStatusBar"));
        var item = Send(Send(bar, Sel("statusItemWithLength:"), -1.0), Sel("retain"));
        _button = Send(item, Sel("button"));

        _menu = Send(Send(Cls("NSMenu"), Sel("alloc")), Sel("init"));
        Send(_menu, Sel("setAutoenablesItems:"), No);
        Send(item, Sel("setMenu:"), _menu);

        Refresh();
        model.Changed += () => OnMain(Refresh);
        model.Start();

        Send(_app, Sel("run"));
    }

    /// <summary>
    /// Runs something on the main thread, where all of AppKit has to be used. Safe to
    /// call from any thread: nothing is allocated here but the queue entry.
    /// </summary>
    private static void OnMain(Action action)
    {
        Pending.Enqueue(action);
        Send(_handler, Sel("performSelectorOnMainThread:withObject:waitUntilDone:"), _drain, IntPtr.Zero, No);
    }

    private static void Drain()
    {
        while (Pending.TryDequeue(out var action)) action();
    }

    // ---------------------------------------------------------------- drawing

    private static void Refresh()
    {
        var view = _model.View;

        SetIcon(view.Reachable ? "tray.png" : "tray-warn.png");
        Send(_button, Sel("setAppearsDisabled:"), Flag(view.AllStandby));   // the system's own dimming
        Send(_button, Sel("setToolTip:"), Str(Tooltip(view)));

        var shape = Shape(view);
        if (shape != _shape)
        {
            _shape = shape;
            Build(view);
        }
        else if (view.Current is { } current)
        {
            Update(current);
        }
    }

    private static string Tooltip(TrayView view) => !view.Reachable
        ? view.Problem ?? "Denon Remote"
        : view.Receivers.Count == 0
            ? "Denon Remote - no receivers yet"
            : "Denon Remote - " + string.Join(", ", view.Receivers.Select(r => r.Name + ": " + r.Status switch
            {
                ReceiverStatus.On => "on",
                ReceiverStatus.Standby => "standby",
                _ => "not answering",
            }));

    /// <summary>Everything that decides which rows the menu has. Values are left out.</summary>
    private static string Shape(TrayView view)
    {
        var current = view.Current;
        return string.Join('\u001f',
        [
            view.Reachable ? "up" : "down:" + view.Problem,
            Shown(view.Address),
            .. view.Receivers.Select(r => $"{r.Id}={r.Name}={r.Status}"),
            "current:" + current?.Id,
            current?.Main is null ? "no-zone" : "zone",
            current?.Playing is null ? "silent" : current.Playing.State is null ? "one-button" : "two-state",
            .. current?.Sources?.Select(s => s.Code + "=" + s.Label) ?? [],
            LoginItem.Enabled ? "login" : "",
        ]);
    }

    private static string Shown(Uri address) => TrayModel.Shown(address);

    private static void SetIcon(string name)
    {
        if (name == _icon) return;
        _icon = name;

        using var png = typeof(MenuBarApp).Assembly.GetManifestResourceStream(name)!;
        var bytes = new byte[png.Length];
        png.ReadExactly(bytes);

        var image = Image(bytes);
        Send(image, Sel("setSize:"), new Size(18, 18));
        Send(image, Sel("setTemplate:"), Yes);     // drawn light or dark to suit the menu bar
        Send(_button, Sel("setImage:"), image);
    }

    private static void Build(TrayView view)
    {
        Actions.Clear();
        InputButtons.Clear();
        _powerSwitch = _muteSwitch = _slider = _volumeLabel = _receiverItem = 0;
        _artView = _titleLabel = _artistLabel = _playButton = 0;
        _artShown = null;
        Send(_menu, Sel("removeAllItems"));

        if (!view.Reachable)
        {
            Add(_menu, Item(view.Problem ?? "Connecting to Denon Remote…", null, enabled: false));
            if (view.Problem is not null) Add(_menu, Item("Try Again", _model.Retry));
        }
        else if (view.Current is not { } r)
        {
            Add(_menu, Item("No receivers yet", null, enabled: false));
            Add(_menu, Item("Add one in Denon Remote", null, enabled: false));
        }
        else
        {
            // The receivers are ordinary rows in a submenu, as wide as their names
            // need. Choosing one closes the menu; nothing else here does.
            if (view.Receivers.Count > 1)
            {
                var others = NewMenu();
                foreach (var other in view.Receivers)
                {
                    var row = Item(other.Name, () => _model.Select(other.Id), ticked: other.Id == r.Id);
                    Send(row, Sel("setImage:"), Dot(other.Status));
                    Add(others, row);
                }
                _receiverItem = Item(r.Name, null);
                Send(_receiverItem, Sel("setSubmenu:"), others);
                Send(_receiverItem, Sel("setImage:"), Dot(r.Status));
                Add(_menu, _receiverItem);
                Line(_menu);
            }

            if (r.Status == ReceiverStatus.NotAnswering)
            {
                Add(_menu, Item("Not Answering", null, enabled: false));
                Add(_menu, Item("Check its power and network. Trying again…", null, enabled: false));
            }
            else
            {
                if (r.Main is not null)
                {
                    Add(_menu, SwitchItem("On", 0, out _powerSwitch));
                    Add(_menu, SwitchItem("Mute", 1, out _muteSwitch));
                    Add(_menu, VolumeItem(r));
                }

                if (r.Playing is not null)
                {
                    if (r.Main is not null) Line(_menu);
                    Add(_menu, PlayingItem());
                }

                if (r.Main is not null && r.Sources is { Count: > 0 } sources)
                {
                    Line(_menu);
                    Add(_menu, InputsItem(sources));
                }

                Update(r);
            }
        }

        Line(_menu);
        Add(_menu, Item("Open Denon Remote", Open, enabled: view.Reachable));
        Add(_menu, Item("Server Address…", AskAddress));
        Add(_menu, Item("Start at Login", () => { LoginItem.Enabled = !LoginItem.Enabled; Refresh(); }, ticked: LoginItem.Enabled));
        Line(_menu);
        Add(_menu, Item("Quit Denon Remote", Quit));
    }

    /// <summary>Brings the controls in the menu into line with the receiver, where they stand.</summary>
    private static void Update(ApiReceiver r)
    {
        if (_receiverItem != 0) Send(_receiverItem, Sel("setImage:"), Dot(r.Status));

        if (_powerSwitch != 0 && r.Main is { } main)
        {
            var on = r.MainOn;
            Send(_powerSwitch, Sel("setState:"), Flag(on));
            Send(_muteSwitch, Sel("setState:"), Flag(on && main.Mute == true));
            Send(_muteSwitch, Sel("setEnabled:"), Flag(on));
            Send(_slider, Sel("setEnabled:"), Flag(on));
            Send(_volumeLabel, Sel("setStringValue:"), Str(on ? r.VolumeText : "–"));

            // Not while it is being dragged: the app's echo of an earlier position
            // would tug the knob back under the pointer.
            if (main.Volume is { } volume && DateTimeOffset.UtcNow - _slid > TimeSpan.FromSeconds(1.5))
                Send(_slider, Sel("setDoubleValue:"), volume);

            for (var i = 0; i < InputButtons.Count; i++)
            {
                Send(InputButtons[i], Sel("setState:"), Flag(_inputs[i].Code == main.Source));
                Send(InputButtons[i], Sel("setEnabled:"), Flag(on));
            }
        }

        if (_titleLabel != 0 && r.Playing is { } playing)
        {
            Send(_titleLabel, Sel("setStringValue:"), Str(playing.Title ?? ""));
            Send(_artistLabel, Sel("setStringValue:"), Str(playing.Artist ?? playing.Album ?? playing.Service ?? ""));
            Send(_playButton, Sel("setImage:"), Symbol(playing.State switch
            {
                "playing" => "pause.fill",
                "paused" => "play.fill",
                _ => "playpause.fill",      // a receiver that does not say which
            }));
            ShowArt(playing.Art);
        }
    }

    /// <summary>The cover, fetched off the main thread; a music note until it arrives, or when there is none.</summary>
    private static void ShowArt(string? path)
    {
        if (path == _artShown) return;
        _artShown = path;
        Send(_artView, Sel("setImage:"), Symbol("music.note"));
        if (path is null) return;

        _ = Task.Run(async () =>
        {
            if (await _model.ArtAsync(path) is not { } bytes) return;
            OnMain(() =>
            {
                if (_artShown != path || _artView == 0) return;
                if (Image(bytes) is var image and not 0) Send(_artView, Sel("setImage:"), image);
            });
        });
    }

    // ---------------------------------------------------------------- the rows

    private static IntPtr NewMenu()
    {
        var menu = Send(Send(Send(Cls("NSMenu"), Sel("alloc")), Sel("init")), Sel("autorelease"));
        Send(menu, Sel("setAutoenablesItems:"), No);
        return menu;
    }

    private static void Add(IntPtr menu, IntPtr item) => Send(menu, Sel("addItem:"), item);
    private static void Line(IntPtr menu) => Add(menu, Send(Cls("NSMenuItem"), Sel("separatorItem")));

    private static IntPtr Item(string title, Action? action, bool ticked = false, bool enabled = true)
    {
        var item = Send(Send(Cls("NSMenuItem"), Sel("alloc")), Sel("initWithTitle:action:keyEquivalent:"),
            Str(title), action is null ? IntPtr.Zero : Sel("act:"), Str(""));
        Send(item, Sel("autorelease"));
        if (action is not null)
        {
            Actions.Add(action);
            Send(item, Sel("setTarget:"), _handler);
            Send(item, Sel("setTag:"), (IntPtr)(Actions.Count - 1));
        }
        Send(item, Sel("setState:"), Flag(ticked));
        Send(item, Sel("setEnabled:"), Flag(enabled));
        return item;
    }

    /// <summary>A green dot for on, a grey one for standby, a red exclamation mark for one that is not answering.</summary>
    private static IntPtr Dot(ReceiverStatus status)
    {
        var fault = status == ReceiverStatus.NotAnswering;
        var colours = fault
            ? Array(Send(Cls("NSColor"), Sel("whiteColor")), Send(Cls("NSColor"), Sel("systemRedColor")))   // the mark, then the disc
            : Array(Send(Cls("NSColor"), Sel(status == ReceiverStatus.On ? "systemGreenColor" : "systemGrayColor")));

        var size = Send(Cls("NSImageSymbolConfiguration"), Sel("configurationWithPointSize:weight:"), fault ? 13.0 : 9.0, 0.0);
        var tint = Send(Cls("NSImageSymbolConfiguration"), Sel("configurationWithPaletteColors:"), colours);
        var config = Send(size, Sel("configurationByApplyingConfiguration:"), tint);
        return Send(Symbol(fault ? "exclamationmark.circle.fill" : "circle.fill"), Sel("imageWithSymbolConfiguration:"), config);
    }

    private static IntPtr ViewItem(double height, out IntPtr view)
    {
        view = Send(Send(Send(Cls("NSView"), Sel("alloc")), Sel("initWithFrame:"), new Rect(0, 0, Width, height)), Sel("autorelease"));
        var item = Item("", null);
        Send(item, Sel("setView:"), view);
        return item;
    }

    private static IntPtr Label(string text, Rect frame, bool secondary = false)
    {
        var label = Send(Cls("NSTextField"), Sel("labelWithString:"), Str(text));
        Send(label, Sel("setFont:"), Send(Cls("NSFont"), Sel("menuFontOfSize:"), secondary ? 11.0 : 0.0));
        if (secondary) Send(label, Sel("setTextColor:"), Send(Cls("NSColor"), Sel("secondaryLabelColor")));
        Send(label, Sel("setLineBreakMode:"), (IntPtr)4);      // cut what does not fit with an ellipsis
        Send(label, Sel("setFrame:"), frame);
        return label;
    }

    /// <summary>A label with a switch at the right, as in the system's own menu-bar panels.</summary>
    private static IntPtr SwitchItem(string title, int tag, out IntPtr control)
    {
        var item = ViewItem(28, out var view);
        Send(view, Sel("addSubview:"), Label(title, new Rect(Inset, 5, 150, 18)));

        control = Send(Send(Send(Cls("NSSwitch"), Sel("alloc")), Sel("init")), Sel("autorelease"));
        Send(control, Sel("setControlSize:"), (IntPtr)1);          // small
        Send(control, Sel("setFrame:"), new Rect(Width - Inset - 34, 4, 34, 20));
        Send(control, Sel("setTag:"), (IntPtr)tag);
        Send(control, Sel("setTarget:"), _handler);
        Send(control, Sel("setAction:"), Sel("toggle:"));
        Send(view, Sel("addSubview:"), control);
        return item;
    }

    /// <summary>"Volume" and its reading over a slider, as one row.</summary>
    private static IntPtr VolumeItem(ApiReceiver r)
    {
        var item = ViewItem(50, out var view);
        Send(view, Sel("addSubview:"), Label("Volume", new Rect(Inset, 27, 100, 18)));

        _volumeLabel = Label("", new Rect(Width - Inset - 100, 27, 100, 18));
        Send(_volumeLabel, Sel("setTextColor:"), Send(Cls("NSColor"), Sel("secondaryLabelColor")));
        // "Right" is 2 on Apple silicon and 1 on Intel Macs.
        Send(_volumeLabel, Sel("setAlignment:"),
            (IntPtr)(RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 2 : 1));
        Send(view, Sel("addSubview:"), _volumeLabel);

        // Up to the ceiling set in the app and no further, so the knob cannot ask for more.
        _slider = Send(Cls("NSSlider"), Sel("sliderWithValue:minValue:maxValue:target:action:"),
            r.Main?.Volume ?? 0, 0.0, Math.Max(r.MaxVolume, 1), _handler, Sel("slide:"));
        Send(_slider, Sel("setContinuous:"), Yes);
        Send(_slider, Sel("setFrame:"), new Rect(Inset - 2, 3, Width - 2 * Inset + 4, 22));
        Send(view, Sel("addSubview:"), _slider);
        return item;
    }

    /// <summary>Cover, title and artist, with previous, play/pause and next under them.</summary>
    private static IntPtr PlayingItem()
    {
        const double art = 48, gap = 10;
        var item = ViewItem(94, out var view);

        _artView = Send(Cls("NSImageView"), Sel("imageViewWithImage:"), Symbol("music.note"));
        Send(_artView, Sel("setImageScaling:"), (IntPtr)3);
        Send(_artView, Sel("setFrame:"), new Rect(Inset, 40, art, art));
        Send(_artView, Sel("setWantsLayer:"), Yes);
        var layer = Send(_artView, Sel("layer"));
        Send(layer, Sel("setCornerRadius:"), 6.0);
        Send(layer, Sel("setMasksToBounds:"), Yes);
        Send(view, Sel("addSubview:"), _artView);

        var left = Inset + art + gap;
        _titleLabel = Label("", new Rect(left, 64, Width - left - Inset, 18));
        _artistLabel = Label("", new Rect(left, 48, Width - left - Inset, 14), secondary: true);
        Send(view, Sel("addSubview:"), _titleLabel);
        Send(view, Sel("addSubview:"), _artistLabel);

        string[] symbols = ["backward.fill", "playpause.fill", "forward.fill"];
        for (var i = 0; i < 3; i++)
        {
            var button = Send(Cls("NSButton"), Sel("buttonWithImage:target:action:"), Symbol(symbols[i]), _handler, Sel("transport:"));
            Send(button, Sel("setBordered:"), No);
            Send(button, Sel("setTag:"), (IntPtr)i);
            Send(button, Sel("setFrame:"), new Rect(Width / 2 - 22 + (i - 1) * 56, 4, 44, 26));
            Send(view, Sel("addSubview:"), button);
            if (i == 1) _playButton = button;
        }
        return item;
    }

    /// <summary>The inputs as one group of radio buttons.</summary>
    private static IntPtr InputsItem(IReadOnlyList<ApiSource> sources)
    {
        const double row = 22;
        _inputs = sources.ToList();

        var item = ViewItem(sources.Count * row + 24, out var view);
        Send(view, Sel("addSubview:"), Label("Input", new Rect(Inset, sources.Count * row + 4, 150, 14), secondary: true));

        for (var i = 0; i < sources.Count; i++)
        {
            var button = Send(Cls("NSButton"), Sel("radioButtonWithTitle:target:action:"), Str(sources[i].Label), _handler, Sel("input:"));
            Send(button, Sel("setFont:"), Send(Cls("NSFont"), Sel("menuFontOfSize:"), 0.0));
            Send(button, Sel("setFrame:"), new Rect(Inset, (sources.Count - 1 - i) * row + 4, Width - 2 * Inset, 18));
            Send(button, Sel("setTag:"), (IntPtr)i);
            Send(view, Sel("addSubview:"), button);
            InputButtons.Add(button);
        }
        return item;
    }

    // ---------------------------------------------------------------- what a click does

    private static void Act(IntPtr self, IntPtr sel, IntPtr sender)
    {
        var tag = (int)Send(sender, Sel("tag"));
        if (tag >= 0 && tag < Actions.Count) Actions[tag]();
    }

    private static void Slide(IntPtr self, IntPtr sel, IntPtr sender)
    {
        _slid = DateTimeOffset.UtcNow;
        var value = Math.Round(SendDouble(sender, Sel("doubleValue")) * 2) / 2;
        _model.SetVolume(value);

        if (_model.View.Current is { } r) Send(_volumeLabel, Sel("setStringValue:"), Str(r.VolumeText));
        Send(_muteSwitch, Sel("setState:"), No);
    }

    /// <summary>On (tag 0) or Mute (tag 1).</summary>
    private static void Toggle(IntPtr self, IntPtr sel, IntPtr sender)
    {
        var on = Send(sender, Sel("state")) != 0;
        if (Send(sender, Sel("tag")) == 0) _model.SetPower(on);
        else _model.SetMute(on);
    }

    private static void PickInput(IntPtr self, IntPtr sel, IntPtr sender)
    {
        var index = (int)Send(sender, Sel("tag"));
        if (index >= 0 && index < _inputs.Count) _model.SetSource(_inputs[index].Code);
    }

    /// <summary>Previous (0), play or pause (1), next (2).</summary>
    private static void Transport(IntPtr self, IntPtr sel, IntPtr sender) =>
        _model.Transport((int)Send(sender, Sel("tag")) switch
        {
            0 => "previous",
            2 => "next",
            _ => "toggle",
        });

    private static void Open()
    {
        try { Process.Start("/usr/bin/open", _model.PageAddress)?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private static void AskAddress()
    {
        var typed = Shown(_model.View.Address);
        while (true)
        {
            var alert = Send(Send(Send(Cls("NSAlert"), Sel("alloc")), Sel("init")), Sel("autorelease"));
            Send(alert, Sel("setMessageText:"), Str("Where is Denon Remote running?"));
            Send(alert, Sel("setInformativeText:"), Str(
                "The address of the app, such as 10.0.1.5:5080. Leave it at localhost to have this menu start its own copy on this Mac."));
            Send(alert, Sel("addButtonWithTitle:"), Str("Save"));
            Send(alert, Sel("addButtonWithTitle:"), Str("Cancel"));

            var field = Send(Send(Send(Cls("NSTextField"), Sel("alloc")), Sel("initWithFrame:"), new Rect(0, 0, 280, 24)), Sel("autorelease"));
            Send(field, Sel("setStringValue:"), Str(typed));
            Send(alert, Sel("setAccessoryView:"), field);

            Send(_app, Sel("activateIgnoringOtherApps:"), Yes);
            Send(Send(alert, Sel("window")), Sel("setInitialFirstResponder:"), field);
            if ((long)Send(alert, Sel("runModal")) != 1000) return;      // 1000 is the first button

            typed = Text(Send(field, Sel("stringValue"))) ?? "";
            if (_model.SetAddress(typed)) return;

            var sorry = Send(Send(Send(Cls("NSAlert"), Sel("alloc")), Sel("init")), Sel("autorelease"));
            Send(sorry, Sel("setMessageText:"), Str("That does not look like an address"));
            Send(sorry, Sel("setInformativeText:"), Str("Try something like 10.0.1.5:5080 or http://nas.local:5080."));
            Send(sorry, Sel("runModal"));
        }
    }

    private static void Quit()
    {
        _model.Dispose();        // stops the copy of the app this menu started, if it did
        Send(_app, Sel("terminate:"), IntPtr.Zero);
    }
}
