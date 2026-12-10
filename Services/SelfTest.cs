using System.Xml.Linq;
using DenonRemote.Models;
using Microsoft.Extensions.Logging.Abstractions;
using DenonRemote.Components;

namespace DenonRemote.Services;

/// <summary>
/// Checks over the parts that have actually had bugs: protocol parsing, command
/// encoding and the XML the two undocumented HTTP APIs speak.
///
/// Run with --self-test. It is a plain flag on the app rather than a test project
/// so it needs no packages and runs anywhere the app runs, CI included.
/// </summary>
public static class SelfTest
{
    private static int _passed;
    private static readonly List<string> Failures = [];

    public static int Run()
    {
        ProtocolParsing();
        ZoneParsing();
        ParameterParsing();
        SystemParsing();
        CommandEncoding();
        GraphicEqPayloads();
        SetupApiParsing();
        LabelTable();
        SetupUiCrawl();
        LegacySourceTable();
        NetworkPlayer();
        AspSetupPages();
        SetupUiMenu();
        ReceiverPacing();
        ReceiverNaming();
        HeosProtocol();
        HttpApi();
        Scenes();
        StatusChecks();
        DataFolder();
        SetupSearch();

        Console.WriteLine();
        Console.WriteLine($"  {_passed} passed, {Failures.Count} failed");
        foreach (var failure in Failures) Console.WriteLine("    FAIL  " + failure);
        Console.WriteLine();

        return Failures.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// The setup-UI capture follows the receiver's own links, so what it refuses to
    /// follow matters more than what it follows: this UI changes settings through
    /// ordinary-looking links.
    /// </summary>
    private static void SetupUiCrawl()
    {
        var origin = new Uri("http://10.0.1.197");

        Check("a submit page is never fetched",
            !HttpProbe.SafeToRead(new Uri("http://10.0.1.197/SETUP/AUDIO/GRAPHICEQ/s_audio.asp")));
        Check("a link carrying a value is never fetched",
            !HttpProbe.SafeToRead(new Uri("http://10.0.1.197/SETUP/AUDIO/d_audio.asp?ch=1&val=3")));
        Check("a plain page is fetched",
            HttpProbe.SafeToRead(new Uri("http://10.0.1.197/SETUP/AUDIO/VOLUME/f_audio.asp")));

        Check("another host is not crawled",
            !HttpProbe.SameOrigin(origin, new Uri("http://denon.com/x.asp")));
        Check("another port is not crawled",
            !HttpProbe.SameOrigin(origin, new Uri("http://10.0.1.197:10443/x.asp")));
        Check("the receiver itself is crawled",
            HttpProbe.SameOrigin(origin, new Uri("http://10.0.1.197/SETUP/f_home.asp")));

        // The zone and player pages build their script tag at runtime, so the file
        // holding all their behaviour is invisible to a tag-only scan.
        var zonePage = """
            <html><body><div id="contents"></div>
            <script type="text/javascript">
              function loadLib(lib){ var s = document.createElement("script"); s.src = lib; }
              setTimeout(function(){
                loadLib('/lib/jquery/jquery.pack.js');
                loadLib('index.js?201112230000');
              }, 500);
            </script></body></html>
            """;
        var found = HttpProbe.ReferencesOf(zonePage).ToList();
        Check("a runtime-loaded script is followed", found.Contains("index.js?201112230000"));
        Check("its library is followed too", found.Contains("/lib/jquery/jquery.pack.js"));

        // ...and a cache-buster on an asset must not be mistaken for a value.
        Check("a cache-busted script is fetched",
            HttpProbe.SafeToRead(new Uri("http://10.0.1.197/MainZone/index.js?201112230000")));

        Check("a fragment is not a separate page",
            new Uri(new Uri("http://h/NetAudio/index.html#").GetLeftPart(UriPartial.Query))
                == new Uri("http://h/NetAudio/index.html"));

        Check("a host with a port is not also guessed at 10443",
            HttpProbe.OriginCandidates("10.0.1.197:8099").SequenceEqual(new[] { "http://10.0.1.197:8099" }));
        Check("a bare host tries the setup API first",
            HttpProbe.OriginCandidates("10.0.1.197")[0] == "https://10.0.1.197:10443");

        // A mistyped flag used to fall through and start the web app instead, which
        // looks exactly like a capture that ran and wrote nothing.
        Check("a mistyped flag is caught",
            StartupOptions.Parse(["--prob", "10.0.1.197"]).Unknown.Contains("--prob"));
        Check("a real flag is not", StartupOptions.Parse(["--probe", "10.0.1.197"]).Unknown.Count == 0);
        Check("probe takes its host", StartupOptions.Parse(["--probe", "10.0.1.197"]).Probe == "10.0.1.197");
        Check("fetch-ui still works", StartupOptions.Parse(["--fetch-ui", "10.0.1.197"]).FetchUi == "10.0.1.197");
        // The host passes its own arguments through; only flags are ours to reject.
        Check("a bare argument is left alone", StartupOptions.Parse(["something"]).Unknown.Count == 0);

        // A stub frame that only redirects: its target is the page with the settings,
        // and following links and frames alone never reaches it.
        var stub = """
            <html><script language="javaScript1.2"><!--
              window.onload = function() { location.href = "d_network_setting_dhcp.asp"; }
            // --></script><body><FORM name="networksetup"></FORM></body></html>
            """;
        Check("a redirect target is followed",
            HttpProbe.ReferencesOf(stub).Contains("d_network_setting_dhcp.asp"));

        Check("an asp page is walked", HttpProbe.IsDocument(new Uri("http://h/SETUP/f_home.asp")));
        Check("an html page is walked", HttpProbe.IsDocument(new Uri("http://h/audio/audio.html")));
        Check("a script is not walked", !HttpProbe.IsDocument(new Uri("http://h/jquery.js")));
    }

    /// <summary>
    /// The pre-HEOS units answer GetRenameSource with an empty document, but publish
    /// the same table in their zone status document as three arrays in step.
    /// </summary>
    private static void LegacySourceTable()
    {
        var zone = XDocument.Parse("""
            <item>
              <InputFuncList>
                <value>CBL/SAT</value><value>Blu-ray</value><value>NETWORK</value>
                <value>TV AUDIO</value><value>PHONO</value>
              </InputFuncList>
              <RenameSource>
                <value><value>Sky Box     </value></value>
                <value><value>Blu-ray     </value></value>
                <value><value>Online Music</value></value>
                <value><value>TV Audio    </value></value>
                <value><value>Phono       </value></value>
              </RenameSource>
              <SourceDelete>
                <value>USE</value><value>DELETE</value><value></value>
                <value>USE</value><value>USE</value>
              </SourceDelete>
            </item>
            """);

        var sources = DeviceProfileReader.ParseLegacySources(zone);

        Check("the renamed input keeps the user's name",
            sources.Any(s => s.Code == "SAT/CBL" && s.Label == "Sky Box"));
        Check("codes are normalised to the protocol's",
            sources.Any(s => s.Code == "NET") && sources.Any(s => s.Code == "TV"));
        Check("a deleted input is hidden", sources.All(s => s.Code != "BD"));

        // This firmware leaves the flag blank on at least one row - and on the very
        // input that was playing. Hiding what is playing is the worse failure.
        Check("a blank flag does not hide an input", sources.Any(s => s.Code == "NET"));
        Check("every other input survives", sources.Count == 4);

        // The arrays need not be the same length.
        var ragged = XDocument.Parse("""
            <item>
              <InputFuncList><value>CD</value><value>TUNER</value></InputFuncList>
              <RenameSource><value><value>Compact Disc</value></value></RenameSource>
              <SourceDelete><value>USE</value></SourceDelete>
            </item>
            """);
        var short_ = DeviceProfileReader.ParseLegacySources(ragged);
        Check("a short rename list is survivable", short_.Count == 2);
        Check("an unnamed input falls back to the catalog",
            short_.Any(s => s.Code == "TUNER" && s.Label.Length > 0));

        // What an AVR-X2500H's setup API said with the main zone on TV Audio and
        // Zone 2 on CBL/SAT: the two inputs in use are flagged 3 and 4, not hidden.
        var renamed = XDocument.Parse("""
            <SourceRename><CharacterMax>12</CharacterMax>
            <Source index="1"><Default>CBL/SAT</Default><Rename>CBL/SAT</Rename></Source>
            <Source index="2"><Default>DVD</Default><Rename>Films</Rename></Source>
            <Source index="6"><Default>TV Audio</Default><Rename>TV Audio</Rename></Source>
            <Source index="8"><Default>AUX2</Default><Rename>AUX2</Rename></Source>
            <Source index="9"><Default>CD</Default><Rename>CD</Rename></Source></SourceRename>
            """);
        var hideSources = XDocument.Parse("""
            <HideSources>
            <Source display="2" index="1"><Hide>4</Hide><Name>CBL/SAT</Name></Source>
            <Source display="3" index="2"><Hide>1</Hide><Name>DVD</Name></Source>
            <Source display="2" index="6"><Hide>3</Hide><Name>TV Audio</Name></Source>
            <Source display="3" index="8"><Hide>1</Hide><Name>AUX2</Name></Source>
            <Source display="3" index="9"><Hide>2</Hide><Name>CD</Name></Source>
            <Source display="3" index="11"><Hide>1</Hide><Name>Tuner</Name></Source></HideSources>
            """);
        var fromSetup = DeviceProfileReader.ResolveSetupSources(renamed, hideSources);
        Check("an input a zone is playing is not hidden",
            fromSetup.Any(s => s.Code == "TV") && fromSetup.Any(s => s.Code == "SAT/CBL"));
        Check("a hidden input is", fromSetup.All(s => s.Code != "CD"));
        Check("an input the catalog lacks is kept", fromSetup.Any(s => s.Code == "AUX2"));
        Check("a rename is used", fromSetup.Any(s => s.Code == "DVD" && s.Label == "Films"));
        Check("inputs that cannot be renamed still appear", fromSetup.Any(s => s.Code == "TUNER"));
        Check("no names, no list", DeviceProfileReader.ResolveSetupSources(null, hideSources).Count == 0);
    }

    /// <summary>
    /// The pre-HEOS network player. This is the document the receiver was actually
    /// serving when it was captured, Spotify playing.
    /// </summary>
    private static void NetworkPlayer()
    {
        var playing = XDocument.Parse("""
            <item>
              <chFlag><value>0</value><value>0</value><value>1</value><value>0</value></chFlag>
              <szLine>
                <value>Now Playing</value>
                <value>Out In The Night</value>
                <value>Arvid Nero</value>
                <value></value>
                <value>Little White Dove</value>
                <value></value><value></value><value></value><value></value><value></value>
              </szLine>
              <NetPlayingTitle><value>Spotify</value></NetPlayingTitle>
              <Art><value>2</value></Art>
              <NetAudioRandom><value>OFF</value></NetAudioRandom>
              <NetAudioRepeat><value>ALL</value></NetAudioRepeat>
              <InputFuncSelect><value>Online Music</value></InputFuncSelect>
            </item>
            """);

        var state = NetAudioClient.Parse(playing)!;

        Check("the screen's heading is read", state.Heading == "Now Playing");
        Check("the service is read", state.Service == "Spotify");
        Check("the input is read", state.Input == "Online Music");
        Check("art is offered", state.HasArt);
        // The receiver answers OFF, ONE or ALL - never "ON" - so reading this as a
        // yes/no left repeat looking permanently off in the panel.
        Check("repeat is read", state.Repeat == RepeatMode.All);
        Check("shuffle is read", !state.Shuffle);
        Check("repeat one is read",
            NetAudioClient.Parse(XDocument.Parse(
                "<item><NetAudioRepeat><value>ONE</value></NetAudioRepeat></item>"))!.Repeat == RepeatMode.One);
        Check("repeat off is read",
            NetAudioClient.Parse(XDocument.Parse(
                "<item><NetAudioRepeat><value>OFF</value></NetAudioRepeat></item>"))!.Repeat == RepeatMode.Off);

        // Playing or browsing: the same commands mean different things, and the
        // receiver's own UI tells them apart by the word in the first line.
        Check("a playing screen is recognised", state.Playing);
        Check("its page keys are hidden", !state.CanPage);

        // Ten slots, five used: the blank tail would otherwise draw as empty rows.
        Check("the blank tail is dropped", state.Lines.Count == 5);
        // ...but a blank between two used lines is part of the screen's shape.
        Check("a gap inside the screen is kept", state.Lines[3] == "");
        Check("the body skips blanks",
            state.Body.SequenceEqual(new[] { "Out In The Night", "Arvid Nero", "Little White Dove" }));
        Check("the cursor line is marked", state.LineFlags[2] == 1);
        Check("other lines are not", state.LineFlags[1] == 0);

        // Browsing a folder. The page keys only appear past seven pages, which is
        // where the receiver's own UI puts the line, and the slot they come from is
        // the last one: "[ 2/ 9]".
        var browsing = NetAudioClient.Parse(XDocument.Parse("""
            <item>
              <szLine>
                <value>Playlists</value>
                <value>Discover Weekly</value><value>Release Radar</value>
                <value>Liked Songs</value><value>On Repeat</value>
                <value>Repeat Rewind</value><value>Daily Mix 1</value>
                <value>Daily Mix 2</value>
                <value>[ 2/ 9]</value>
              </szLine>
            </item>
            """))!;

        Check("a list screen is not playing", !browsing.Playing);
        Check("its page count is read", browsing.Pages == 9);
        Check("a long list offers the page keys", browsing.CanPage);

        var shortList = NetAudioClient.Parse(XDocument.Parse("""
            <item><szLine><value>Playlists</value><value>Liked Songs</value>
            <value/><value/><value/><value/><value/><value/>
            <value>[ 1/ 3]</value></szLine></item>
            """))!;
        Check("a short list does not", !shortList.CanPage);

        // "Repeat Rewind" is a playlist name, not a mode - only the first line counts.
        Check("a word further down the screen is not a playing marker", !browsing.Playing);

        // The receiver escapes its lines for HTML before putting them in the XML, so
        // they arrive escaped twice and XML parsing only undoes the outer layer. The
        // player was showing literal "&gt;" and "&#39;" in station and track names.
        var escaped = NetAudioClient.Parse(XDocument.Parse("""
            <item>
              <szLine>
                <value>Rock &amp;amp; Roll</value>
                <value>Rush &amp;gt; Moving Pictures</value>
                <value>Sinéad O&amp;#39;Connor</value>
                <value>P3 &amp;quot;Din Gata&amp;quot;</value>
              </szLine>
              <NetPlayingTitle><value>Sveriges Radio P3 &amp;amp; P4</value></NetPlayingTitle>
            </item>
            """))!;

        Check("an escaped ampersand reads as one", escaped.Lines[0] == "Rock & Roll");
        Check("an escaped angle bracket reads as one", escaped.Lines[1] == "Rush > Moving Pictures");
        Check("a numeric entity reads as its character", escaped.Lines[2] == "Sinéad O'Connor");
        Check("escaped quotes read as quotes", escaped.Lines[3] == "P3 \"Din Gata\"");
        Check("the service name is decoded too", escaped.Service == "Sveriges Radio P3 & P4");

        // A bare ampersand is not an entity and must survive untouched.
        Check("a plain ampersand is left alone", NetAudioClient.Text("R&B Classics") == "R&B Classics");

        // An idle player says so with an empty buffer rather than by not answering.
        var idle = NetAudioClient.Parse(XDocument.Parse("""
            <item><szLine><value></value><value></value></szLine><Art><value>0</value></Art></item>
            """))!;
        Check("an empty screen is idle", idle.Idle);
        Check("no art is offered when there is none", !idle.HasArt);

        // The command the UI itself sends, field for field.
        var body = NetAudioClient.Body("CurDown");
        Check("a command names the player", body["cmd0"] == "PutNetAudioCommand/CurDown");
        Check("a command asks for a fresh status", body["cmd1"] == "aspMainZone_WebUpdateStatus/");
        Check("a command carries the zone", body["ZoneName"] == "MAIN ZONE");

        Check("the status document is where the UI reads it",
            NetAudioClient.StatusUrl("10.0.1.197")
                == "http://10.0.1.197/goform/formNetAudio_StatusXml.xml");
        Check("commands go where the UI posts them",
            NetAudioClient.CommandUrl("10.0.1.197") == "http://10.0.1.197/NetAudio/index.put.asp");
    }

    /// <summary>
    /// The pre-HEOS setup pages. These fragments are the real markup, verbatim -
    /// including the parts that caused each bug noted below.
    /// </summary>
    private static void AspSetupPages()
    {
        // Radios, with the checked one carrying the current value.
        var speakers = AspSetupClient.Parse("""
            <FORM name="spsetup" action="s_speakersetup.asp" method="POST">
            <INPUT type='hidden' name='setPureDirectOn' value='OFF'>
            <INPUT type='hidden' name='setSetupLock' value='OFF'>
            <div class="Title">Speakers/Speaker Config.</div>
            <div class="HelpText">Selects the use and size of each speaker</div>
            <TABLE>
            <TR><TD nowrap><B>&nbsp;&nbsp;Front</B></TD><TD>
              <INPUT type='radio' name='radioSpConfigFr' value='Large' onClick='radioBtn()'>Large<INPUT type='radio' name='radioSpConfigFr' value='Small' onClick='radioBtn()' checked>Small
            </TD></TR>
            <TR><TD nowrap><B>&nbsp;&nbsp;Subwoofer</B></TD><TD>
              <INPUT type='radio' name='radioSpConfigSw' value='1spkr' onClick='radioBtn()'>1 spkr<INPUT type='radio' name='radioSpConfigSw' value='2spkrs' onClick='radioBtn()' checked>2 spkrs<INPUT type='radio' name='radioSpConfigSw' value='None' onClick='radioBtn()'>None
            </TD></TR>
            </TABLE></FORM>
            """)!;

        Check("the page names itself", speakers.Title == "Speakers/Speaker Config.");
        Check("the page explains itself", speakers.Help.StartsWith("Selects the use"));
        Check("a radio group is one setting", speakers.Rows.Count == 2);
        Check("the checked radio is the value",
            speakers.Rows[0].Value == "Small" && speakers.Rows[0].Label == "Front");
        Check("its siblings are the choices",
            speakers.Rows[1].Options.Select(o => o.Text).SequenceEqual(new[] { "1 spkr", "2 spkrs", "None" }));
        Check("an unlocked page is unlocked", !speakers.Locked);

        // Pure Direct and Setup Lock are the receiver's own refusals.
        var locked = AspSetupClient.Parse("""
            <FORM action="s_speakersetup.asp"><INPUT type='hidden' name='setPureDirectOn' value='ON'>
            <TABLE><TR><TD><B>Front</B></TD><TD><INPUT type='radio' name='r' value='A' checked>A</TD></TR></TABLE></FORM>
            """)!;
        Check("Pure Direct locks the page", locked.LockedBy == "Pure Direct is on");
        Check("and every setting on it", locked.Rows.All(r => r.Locked));

        // A leading dash is indentation on a label - and a minus sign on a value.
        var volume = AspSetupClient.Parse("""
            <FORM action="s_audio.asp"><TABLE>
            <TR><TD><B> -Limit</B></TD><TD>
              <select name='listLimit'><OPTION value='OFF' selected>Off</OPTION><OPTION value='M20'>-20dB</OPTION></SELECT>
            </TD></TR></TABLE></FORM>
            """)!;
        Check("an indented label loses its dash", volume.Rows[0].Label == "Limit");
        Check("a negative value keeps its minus",
            volume.Rows[0].Options.Any(o => o.Text == "-20dB"));

        // A radio group beside its text box is one setting in two parts, not a table.
        var pair = AspSetupClient.Parse("""
            <FORM action="s_audio.asp"><TABLE>
            <TR><TD><B>Power On Level</B></TD><TD>
              <INPUT type='radio' name='radioPw' value='LAST' checked>Last<INPUT type='radio' name='radioPw' value='LVL'>Level
              <INPUT type='text' name='textPw' value='45'>
            </TD></TR></TABLE></FORM>
            """)!;
        Check("a setting and its box are not a table", pair.Rows.All(r => r.Index is null));
        Check("the setting is named once", pair.Rows.Count(r => r.Label == "Power On Level") == 1);

        // Input assign is a table, and says so with an empty corner cell.
        var assign = AspSetupClient.Parse("""
            <FORM action="s_InputAssign.asp"><TABLE>
            <tr><td></td><td><B>HDMI</B></td><td><B>DIGITAL</B></td></tr>
            <tr><TD><B>CBL/SAT</B></td>
              <TD><select name='listHdmiAssignSAT/CBL'><OPTION value='HD1' selected>1</OPTION><OPTION value='HD2'>2</OPTION></SELECT></td>
              <TD><select name='listDigitalAssignSAT/CBL'><OPTION value='CO1' selected>COAX1</OPTION><OPTION value='OFF'>-</OPTION></SELECT></td>
            </tr>
            <tr><TD><B>DVD</B></td>
              <TD><select name='listHdmiAssignDVD'><OPTION value='HD1'>1</OPTION><OPTION value='HD2' selected>2</OPTION></SELECT></td>
              <TD><select name='listDigitalAssignDVD'><OPTION value='CO1'>COAX1</OPTION><OPTION value='OFF' selected>-</OPTION></SELECT></td>
            </tr></TABLE></FORM>
            """)!;
        Check("the header names the columns",
            assign.Rows.Select(r => r.Name).Distinct().SequenceEqual(new[] { "HDMI", "DIGITAL" }));
        Check("the rows are the sources",
            assign.Rows.Select(r => r.Index).Distinct().SequenceEqual(new[] { "CBL/SAT", "DVD" }));
        Check("each cell keeps its own value",
            assign.Rows.Single(r => r.Index == "DVD" && r.Name == "HDMI").Value == "HD2");
        // The heading is shared down the column; a write needs the one control's name.
        Check("a cell knows the field that posts it",
            assign.Rows.Single(r => r.Index == "DVD" && r.Name == "HDMI").PostName == "listHdmiAssignDVD");
        Check("and cells in a column post to different fields",
            assign.Rows.Where(r => r.Name == "HDMI").Select(r => r.PostName).Distinct().Count() == 2);
        Check("an ordinary setting posts under its own name",
            speakers.Rows[0].PostName == "radioSpConfigFr");

        // Hide Sources has a row of two plain cells - "CBL/SAT | ZONE 2" - that is
        // not a header. Reading it as one turned every source below into a cell.
        var hide = AspSetupClient.Parse("""
            <FORM action="s_Delete.asp"><TABLE>
            <TR><TD><b>&nbsp;&nbsp;CBL/SAT     </b></TD><TD height='30'> ZONE 2</TD></TR>
            <TR><TD><b>&nbsp;&nbsp;DVD         </b></TD><TD><INPUT type='radio' name='DVD' value='USE' checked>Show<INPUT type='radio' name='DVD' value='DEL'>Hide</TD></TR>
            <TR><TD><b>&nbsp;&nbsp;Blu-ray     </b></TD><TD><INPUT type='radio' name='BD' value='USE' checked>Show<INPUT type='radio' name='BD' value='DEL'>Hide</TD></TR>
            </TABLE></FORM>
            """)!;
        Check("two plain cells are not a header", hide.Rows.All(r => r.Index is null));
        Check("the sources stay a list",
            hide.Rows.Select(r => r.Label).SequenceEqual(new[] { "DVD", "Blu-ray" }));

        // Source Level opens its table with a cell and no row at all.
        var rowless = AspSetupClient.Parse("""
            <FORM action="s_inputsetup.asp"><TABLE><TD height='30'><B>Source Level</B></TD>
            <TD height='30'><INPUT type='text' name='textSourceLevelDigital' value='0'>dB</TD></TABLE></FORM>
            """)!;
        Check("a table with no row still reads", rowless.Rows.Count == 1);
        Check("and reads correctly",
            rowless.Rows[0].Label == "Source Level" && rowless.Rows[0].Value == "0");

        // Channel levels are sliders driving a hidden field, which is the real name.
        var levels = AspSetupClient.Parse("""
            <FORM action="s_speakersetup.asp"><TABLE>
            <TR><TD><B>Front L</B></TD><TD><input id='RangeCVFL' type='range' value='-1.5' min='-12' max='12' step='0.5'/><span>-1.5</span><INPUT type='hidden' name='textCVFL' value='-1.5'></TD></TR>
            </TABLE></FORM>
            """)!;
        Check("a slider is read", levels.Rows.Count == 1 && levels.Rows[0].Value == "-1.5");
        Check("it takes its companion's name", levels.Rows[0].Name == "textCVFL");

        // A stub page reads as empty; the reader has to go on to the real one.
        var stubPage = AspSetupClient.Parse("""
            <html><script>window.onload = function(){ location.href = "d_network_setting_dhcp.asp"; }</script>
            <FORM name="networksetup" method="POST"><INPUT type='hidden' name='setPureDirectOn' value='OFF'></FORM></html>
            """)!;
        Check("a redirect stub has no settings", stubPage.Rows.Count == 0);

        // ------------------------------------------------------------ posting
        //
        // A change is applied by posting the whole form exactly as the browser does,
        // so there is never a question of whether a partial post is accepted. What
        // matters is completeness: a field left out is one the receiver may read as
        // cleared. These follow the HTML rules for which controls are successful,
        // and the same pages were diffed field-for-field against Chromium's own
        // submission (twelve shapes, 165 fields, identical).
        const string form = """
            <FORM name="spsetup" action="s_speakersetup.asp" method="POST" target="spsetup2">
            <INPUT type='hidden' name='setPureDirectOn' value='OFF'>
            <INPUT type='radio' name='mode' value='A' checked>A<INPUT type='radio' name='mode' value='B'>B
            <INPUT type='checkbox' name='on' value='yes' checked><INPUT type='checkbox' name='off' value='yes'>
            <INPUT disabled type='text' name='port' value="00000">
            <INPUT type='text' name='level' value='-3.5'>
            <INPUT type='button' name='apply' value='Set'>
            <select name='freq'><OPTION value='40Hz'>40Hz</OPTION><OPTION value='60Hz' selected>60Hz</OPTION></SELECT>
            <select name='first'><OPTION value='X'>X</OPTION><OPTION value='Y'>Y</OPTION></SELECT>
            </FORM>
            """;

        var fields = AspSetupClient.Fields(form);
        string? Sent(string name) => fields.Where(f => f.Key == name).Select(f => f.Value).FirstOrDefault();

        Check("the hidden guard is sent", Sent("setPureDirectOn") == "OFF");
        Check("only the checked radio is sent",
            Sent("mode") == "A" && fields.Count(f => f.Key == "mode") == 1);
        Check("a ticked box is sent", Sent("on") == "yes");
        Check("an unticked box is not", Sent("off") is null);
        Check("a disabled control is not sent", Sent("port") is null);
        Check("a text box is sent with its value", Sent("level") == "-3.5");
        Check("a button is not sent", Sent("apply") is null);
        Check("a select sends its selection", Sent("freq") == "60Hz");
        // A select with nothing marked still submits - its first option is chosen.
        Check("a select with no selection sends its first", Sent("first") == "X");

        var post = AspSetupClient.BuildPost(form, "freq", "80Hz")!;
        Check("a change replaces one field",
            post.Single(f => f.Key == "freq").Value == "80Hz");
        Check("and leaves every other alone",
            post.Count == fields.Count && post.Single(f => f.Key == "mode").Value == "A");
        Check("a field the page lacks is refused",
            AspSetupClient.BuildPost(form, "notThere", "1") is null);

        // ------------------------------------------------ values behind a Set
        //
        // A text box on these pages is paired with a hidden flag that its Set button
        // turns on before submitting. Post the number without the flag and the
        // receiver takes the post and ignores the number.
        const string delay = """
            <FORM name="surrParaForm" action="s_audio.asp" method="POST">
            <INPUT type='hidden' name='setPureDirectOn' value='OFF'>
            <INPUT type='hidden' name='setSetupLock' value='OFF'>
            <TABLE><TR><TD><b>Audio Delay</b></TD><TD>
              <INPUT type='text' name='textAudioDelay' size='4' value='0'>ms
              <INPUT type='button' name='setbtnAudioDelay' value='Set' onClick='buttonClickSetAudioDelay()'>
              <INPUT type='hidden' name='setAudioDelay' value='off'>
            </TD></TR></TABLE></FORM>
            """;

        var delayPage = AspSetupClient.Parse(delay)!;
        var box = delayPage.Rows.Single(r => r.Label == "Audio Delay");
        Check("a Set value is read", box.Value == "0" && box.PostName == "textAudioDelay");
        Check("its flag is found by name", box.Arm == "setAudioDelay");
        Check("and it is not a dropdown", !box.HasOptions);

        var armed = AspSetupClient.BuildPost(delay,
            [new("textAudioDelay", "120"), new("setAudioDelay", "on")])!;
        Check("the number is posted", armed.Single(f => f.Key == "textAudioDelay").Value == "120");
        Check("with its flag armed", armed.Single(f => f.Key == "setAudioDelay").Value == "on");
        Check("the guards ride along", armed.Any(f => f.Key == "setPureDirectOn"));
        Check("and the button never does", armed.All(f => f.Key != "setbtnAudioDelay"));

        // Channel levels put four boxes behind one flag, so the name rule cannot apply.
        const string sliders = """
            <FORM action="s_speakersetup.asp">
            <INPUT type='hidden' name='setPureDirectOn' value='OFF'>
            <INPUT type='hidden' name='setSetupLock' value='OFF'>
            <TABLE><TR><TD><B>Front L</B></TD><TD>
              <input id='RangeCVFL' type='range' value='-1.5'/><INPUT type='hidden' name='textCVFL' value='-1.5'>
            </TD></TR></TABLE>
            <INPUT type='button' name='setbtnCLA' value='Set'><INPUT type='hidden' name='setCLA' value='off'>
            </FORM>
            """;
        Check("a page with one flag of its own uses it",
            AspSetupClient.ArmFor(sliders, "textCVFL") == "setCLA");
        // The two guards are not arming flags, and a page with none offers no edit.
        Check("the guards are never mistaken for it",
            AspSetupClient.ArmFor("<INPUT type='hidden' name='setPureDirectOn' value='OFF'>", "textX") is null);

        // The menus are read from the receiver, so what is listed here is only where
        // to start - and it must never start at something that acts.
        Check("the roots are framesets", AspCatalog.Roots.All(r => r.Path.Contains("/f_")));
        Check("no root is a submit page", AspCatalog.Roots.All(r => !r.Path.Contains("/s_")));

        // Relative links resolve against the page they were found on. Getting this
        // wrong sends every menu one directory adrift.
        Check("a sibling resolves",
            AspSetupClient.Resolve("/SETUP/NETWORK/MENU/d_right_network.asp", "../CONNECTION/f_network_setting_dhcp.asp")
                == "/SETUP/NETWORK/CONNECTION/f_network_setting_dhcp.asp");
        Check("a frame beside its frameset resolves",
            AspSetupClient.Resolve("/SETUP/SPEAKERS/SPEAKERCONFIG/f_speakersetup.asp", "d_speakersetup.asp")
                == "/SETUP/SPEAKERS/SPEAKERCONFIG/d_speakersetup.asp");
        Check("a section resolves from the home menu",
            AspSetupClient.Resolve("/SETUP/Home/d_left_home.asp", "../AUDIO/f_audio.asp")
                == "/SETUP/AUDIO/f_audio.asp");
        Check("an absolute link is left alone",
            AspSetupClient.Resolve("/SETUP/Home/d_left_home.asp", "/lib/jquery.js") == "/lib/jquery.js");
    }

    /// <summary>
    /// The HEOS-generation receiver's own setup UI, which describes its menu in
    /// JavaScript. Fragments below are that code's real shape.
    /// </summary>
    private static void SetupUiMenu()
    {
        // Two dictionaries, merged by the UI. A key in both must take the non-empty
        // one: read naively, "Speaker Config." comes back as an empty string.
        const string strings = """
            var languageStrings={hashStrings_adv:{A_1570:["Amp Assign","Verstärker"],A_1571:["","" ],
            A_4051:["Speakers","Lautsprecher"]},hashStrings_hd:{A_1570:["Amp Assign","Verstärker"],
            A_1571:["Speaker Config.","Lautsprecher"],A_9999:["Say \"go\"","x"]}};
            """;

        var words = AjaxUiReader.Strings(strings);
        Check("a label is read", words["A_1570"] == "Amp Assign");
        Check("the non-empty dictionary wins", words["A_1571"] == "Speaker Config.");
        Check("an escape is undone", words["A_9999"] == "Say \"go\"");

        const string constants = """
            CONFIG_AMPASSIGN:"2",CONFIG_SPEAKERCONFIG:"3",XML_BASS_TAG:"Bass"
            """;
        Check("a type number is read", AjaxUiReader.Types(constants)["CONFIG_SPEAKERCONFIG"] == 3);
        Check("a tag that is not a type is skipped", !AjaxUiReader.Types(constants).ContainsKey("XML_BASS_TAG"));
        // CONFIG_OPTION_* number the choices inside a setting, not settings, and
        // their numbers collide with real ones.
        const string withOptions = """
            CONFIG_AUDYSSEY:"9",CONFIG_OPTION_AUDYSSEY_MULTEQ:"2"
            """;
        Check("an option index is not a screen",
            !AjaxUiReader.Types(withOptions).ContainsKey("CONFIG_OPTION_AUDYSSEY_MULTEQ"));
        Check("but the setting it belongs to is",
            AjaxUiReader.Types(withOptions)["CONFIG_AUDYSSEY"] == 9);

        // The menu: an array of constants with an array of labels beside it.
        const string menu = """
            x.getSetupMenuCallback=function(e){var t=[g.CONFIG_SETUPMENU,s.CONFIG_AMPASSIGN,s.CONFIG_SPEAKERCONFIG],
            n=[str.getString("A_4051",globalsSettings.getLanguage()),str.getString("A_1570",globalsSettings.getLanguage()),
            str.getString("A_1571",globalsSettings.getLanguage())];return n};
            """;
        var order = AjaxUiReader.Menu(menu);
        Check("the menu gives an order", order.Count == 3);
        Check("in the receiver's own order", order[1] == "CONFIG_AMPASSIGN");
        Check("and nothing at all is fine", AjaxUiReader.Menu("var t=[];").Count == 0);

        // Names come from the string table by name, not from pairing: CONFIG_TVFORMAT
        // and "TV Format" are the same word without the spaces. That reaches the
        // sections whose menus name nothing at all.
        var byName = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TVFORMAT"] = "TV Format",
            ["CENTERLEVELADJUST"] = "Center Level Adjust",
            ["ZONE2SETUP"] = "ZONE2 Setup",
        };

        Check("a setting is named by its own word",
            AjaxUiReader.Name("CONFIG_TVFORMAT", byName) == "TV Format");
        Check("running words apart is no obstacle",
            AjaxUiReader.Name("CONFIG_CENTERLEVELADJUST", byName) == "Center Level Adjust");
        Check("nor are digits", AjaxUiReader.Name("CONFIG_ZONE2SETUP", byName) == "ZONE2 Setup");
        Check("an unknown one keeps something readable",
            AjaxUiReader.Name("CONFIG_SPEAKER_LAYOUT", byName) == "Speaker Layout");
        var naming = AjaxUiReader.Naming.From(
            ["Network/Crestron Connected", "Quick Select Names", "General/Quick Select", "Setup Options", "HDMI Setup"]);
        Check("a breadcrumb names a screen",
            AjaxUiReader.Name("CONFIG_CRESTRONCONNECTED", naming) == "Crestron Connected");
        Check("a run-together name is split into the table's words",
            AjaxUiReader.Name("CONFIG_QUICKSELECTOPTIONS", naming) == "Quick Select Options");
        Check("in the table's own casing",
            AjaxUiReader.Name("CONFIG_HDMISETUPOPTIONS", naming) == "HDMI Setup Options");
        Check("a word the table lacks stays readable",
            AjaxUiReader.Name("CONFIG_BRAND_NEWTHING", naming) == "Brand Newthing");
        Check("the receiver's own misspelling is read as meant",
            AjaxUiReader.Name("CONFIG_SETUP_SETTIMGS", AjaxUiReader.Naming.From(["Setup", "Settings"])) == "Setup Settings");
        Check("a word only written lower case is capitalised",
            AjaxUiReader.Name("CONFIG_SETUPLOG", AjaxUiReader.Naming.From(["Setup", "see the log"])) == "Setup Log");
        Check("normalising ignores case, spaces and punctuation",
            AjaxUiReader.Normalise("Speaker Config.") == AjaxUiReader.Normalise("SPEAKERCONFIG"));

        // Everything the receiver declares is listed, menu or no menu: the menu only
        // says what comes first.
        var declared = new[] { "CONFIG_A", "CONFIG_B", "CONFIG_C" };
        Check("the menu orders what it mentions",
            AjaxUiReader.Order(declared, ["CONFIG_C", "CONFIG_A"]).SequenceEqual(
                new[] { "CONFIG_C", "CONFIG_A", "CONFIG_B" }));
        Check("and nothing declared is dropped",
            AjaxUiReader.Order(declared, []).OrderBy(x => x).SequenceEqual(declared));
        Check("a menu entry the section does not have is ignored",
            !AjaxUiReader.Order(declared, ["CONFIG_Z"]).Contains("CONFIG_Z"));
    }

    /// <summary>
    /// What a receiver is called is the user's business, not the unit's. Discovery
    /// only seeds the name with the model number, which is no help at all with two
    /// of them in the house.
    /// </summary>
    private static void ReceiverNaming()
    {
        static ReceiverConfig Unit(string name = "") =>
            new() { Host = "10.0.1.197", Model = "AVR-X4100W", Name = name };

        var named = Unit();
        named.SetName("Living room");
        Check("a receiver takes the name it is given", named.Name == "Living room");

        named.SetName("  Kitchen  ");
        Check("a name is trimmed", named.Name == "Kitchen");

        // Clearing it must return to the seed, not leave an unnamed row in the list.
        named.SetName("");
        Check("clearing a name falls back to the model", named.Name == "AVR-X4100W");

        named.SetName("   ");
        Check("so does blanking it with spaces", named.Name == "AVR-X4100W");

        named.SetName(null);
        Check("and so does no name at all", named.Name == "AVR-X4100W");

        // A receiver added by address, before it has said what it is.
        var unknown = new ReceiverConfig { Host = "10.0.1.50" };
        unknown.SetName("");
        Check("a receiver that has not said its model is named by address",
            unknown.Name == "10.0.1.50");
    }

    /// <summary>
    /// The receiver buckles under rapid requests, so the app queues behind itself and
    /// tries again. Which answers count as buckling is the whole of it: retrying a
    /// real refusal would be pointless, and not retrying a dropped connection is how
    /// a setting comes to look like one the receiver does not have.
    /// </summary>
    private static void ReceiverPacing()
    {
        static ProbeResult Result(int status, string? error = null) =>
            new("GET", "https://x/ajax/video/get_config?type=9", status, "text/xml", "", error);

        Check("a refused connection is worth another go",
            Result(0, "Connection refused (10.0.1.120:10443)").Dropped);
        Check("so is a timeout",
            Result(0, "The request was canceled due to the configured HttpClient.Timeout").Dropped);
        Check("so is a failed handshake",
            Result(0, "The SSL connection could not be established").Dropped);
        Check("so is a 503", Result(503).Dropped);

        // These are answers. Asking again would only be rude - and on the X2500H a
        // missing config type answers 500, consistently, with the next type fine. It
        // was in here, and retrying every one of those four times over was adding
        // hundreds of requests to the sweep that made the receiver fall over.
        Check("a 500 is an answer", !Result(500).Dropped);
        Check("a 403 is an answer", !Result(403).Dropped);
        Check("a 404 is an answer", !Result(404).Dropped);
        Check("and so is a 200", !Result(200).Dropped);

        // The waits are watched rather than waited through: the ladder is fourteen
        // seconds and a self-test should not take that long.
        var waited = new List<TimeSpan>();
        var slept = ReceiverGate.Sleep;
        ReceiverGate.Sleep = (span, _) => { waited.Add(span); return Task.CompletedTask; };
        try
        {
            // A port with nothing behind it is not a receiver under strain. Without
            // this, establishing that the legacy API is absent cost fourteen seconds
            // per request and turned a sweep into a five-minute wait.
            var silent = 0;
            ReceiverGate.RunAsync("gate-nothing-there",
                () => { silent++; return Task.FromResult(0); },
                _ => true, CancellationToken.None).GetAwaiter().GetResult();
            Check("a host that never answered is not retried", silent == 1);
            Check("and nothing is waited for it", waited.Count == 0);

            // Everything below is about a receiver that has answered and then
            // falters, which is the case that matters: it answered sixty-four times
            // and then refused twenty-five in a row.
            static void Answer(string host) => ReceiverGate.RunAsync(
                host, () => Task.FromResult(0), _ => false, CancellationToken.None).GetAwaiter().GetResult();

            // The gate hands back the first answer that is not the receiver buckling.
            Answer("gate-settles");
            var tries = 0;
            var settled = ReceiverGate.RunAsync("gate-settles",
                () => { tries++; return Task.FromResult(tries); },
                n => n < 2, CancellationToken.None).GetAwaiter().GetResult();
            Check("it tries again after a drop", settled == 2 && tries == 2);

            // ...and gives up rather than hammering it forever.
            Answer("gate-gives-up");
            waited.Clear();
            var forever = 0;
            ReceiverGate.RunAsync("gate-gives-up",
                () => { forever++; return Task.FromResult(0); },
                _ => true, CancellationToken.None).GetAwaiter().GetResult();
            Check("but not forever", forever == ReceiverGate.MaxAttempts);

            // Backing off harder each time, because the receiver does not come back
            // between one request and the next.
            var recoveries = waited.TakeLast(ReceiverGate.MaxAttempts - 1).ToList();
            Check("it backs off further every time",
                recoveries.Count == ReceiverGate.MaxAttempts - 1
                && recoveries.Zip(recoveries.Skip(1)).All(p => p.Second >= p.First * 2)
                && recoveries[0] >= TimeSpan.FromSeconds(2));

            // A sweep nobody is watching waits longer between requests than a menu
            // someone just opened.
            waited.Clear();
            Answer("gate-bulk");
            ReceiverGate.RunAsync("gate-bulk", () => Task.FromResult(0), _ => false,
                CancellationToken.None, ReceiverPace.Bulk).GetAwaiter().GetResult();
            var bulk = waited.LastOrDefault();

            waited.Clear();
            Answer("gate-live");
            ReceiverGate.RunAsync("gate-live", () => Task.FromResult(0), _ => false,
                CancellationToken.None).GetAwaiter().GetResult();
            var live = waited.LastOrDefault();

            Check("bulk work waits longer than interactive", bulk > live && live > TimeSpan.Zero);

            // And once it has faltered, everything on that receiver slows down - not
            // only the retries of the request that failed. gate-gives-up dropped four
            // in a row a moment ago, so even an ordinary interactive request to it
            // should still be on the slow lane.
            waited.Clear();
            ReceiverGate.RunAsync("gate-gives-up", () => Task.FromResult(0), _ => false,
                CancellationToken.None).GetAwaiter().GetResult();
            Check("a receiver that faltered stays on a slow lane", waited.LastOrDefault() > bulk);

            // One box, two servers. A successful read on the setup port used to mark
            // the whole receiver as answering, so every refusal on port 80 - which
            // has no server at all on some firmware - was treated as it falling over.
            Answer("10.9.9.9:10443");
            waited.Clear();
            var onPort80 = 0;
            ReceiverGate.RunAsync("10.9.9.9:80",
                () => { onPort80++; return Task.FromResult(0); },
                _ => true, CancellationToken.None).GetAwaiter().GetResult();
            Check("a dead port is not retried because another port answered", onPort80 == 1);

            // ...but both ports still queue behind one another, because it is one
            // small server behind all of it.
            Check("and the two ports share a queue", waited.Count == 1);
        }
        finally
        {
            ReceiverGate.Sleep = slept;
        }
    }

    // ---------------------------------------------------------------- checks

    private static void ProtocolParsing()
    {
        var client = NewClient();

        Feed(client, "PWON", "ZMON", "MV455", "MVMAX 80", "MUOFF", "SISAT/CBL", "MSDOLBY DIGITAL");

        Check("power on", client.State.Power == true);
        Check("main zone on", client.State.Main.Power == true);
        Check("volume half step", client.State.Main.Volume == 45.5);
        Check("volume max", client.State.VolumeMax == 80);
        Check("not muted", client.State.Main.Mute == false);
        Check("source", client.State.Main.Source == "SAT/CBL");
        Check("sound mode", client.State.SoundMode == "DOLBY DIGITAL");

        Feed(client, "MV45");
        Check("whole step volume", client.State.Main.Volume == 45);

        // MVMAX must not be read as a volume.
        Feed(client, "MVMAX 98");
        Check("MVMAX is not the volume", client.State.Main.Volume == 45 && client.State.VolumeMax == 98);

        // Quick Select arrives on the MS prefix but is not a sound mode.
        Feed(client, "MSQUICK3");
        Check("quick select", client.State.QuickSelect == 3 && client.State.SoundMode == "DOLBY DIGITAL");
    }

    private static void ZoneParsing()
    {
        var client = NewClient();
        Feed(client, "Z2ON", "Z235", "Z2MUON", "Z2SAT/CBL", "Z3OFF", "Z330");

        Check("zone 2 power", client.State.Zone2.Power == true);
        Check("zone 2 volume", client.State.Zone2.Volume == 35);
        Check("zone 2 mute", client.State.Zone2.Mute == true);
        Check("zone 2 source", client.State.Zone2.Source == "SAT/CBL");
        Check("zone 3 power", client.State.Zone3.Power == false);
        Check("zone 3 volume", client.State.Zone3.Volume == 30);
        Check("zone 3 seen", client.State.Zone3Seen);
    }

    private static void ParameterParsing()
    {
        var client = NewClient();
        Feed(client,
            "PSBAS 56", "PSTRE 44", "PSSWL 505", "PSDYNEQ ON", "PSDYNVOL MED",
            "PSMULTEQ:FLAT", "PSRSTR MODE2", "PSTONE CTRL ON",
            "PSCINEMA EQ.ON", "PSLOM OFF", "PSDRC HI",
            "CVFL 50", "CVC 505", "CVEND", "SLP 060");

        Check("bass", client.State.Audio.Bass == 56);
        Check("treble", client.State.Audio.Treble == 44);
        Check("subwoofer half step", client.State.Audio.Subwoofer == 50.5);
        Check("no subwoofer switch unless the receiver mentions one", client.State.Audio.SubwooferAdjust is null);

        // What an AVR-X4100W answers to "PSSWL ?".
        var twoSubs = NewClient();
        Feed(twoSubs, "PSSWL OFF", "PSSWL 50", "PSSWL2 515");
        Check("subwoofer level switch", twoSubs.State.Audio.SubwooferAdjust == false);
        Check("the switch is not a level", twoSubs.State.Audio.Subwoofer == 50);
        Check("second subwoofer", twoSubs.State.Audio.Subwoofer2 == 51.5);

        Check("switching the subwoofer level on",
            Sent(twoSubs, () => twoSubs.SetSubwooferAdjust(true)) == "PSSWL ON");
        Check("setting the second subwoofer",
            Sent(twoSubs, () => twoSubs.SetSubwoofer2(52.5)) == "PSSWL2 525");
        Check("and asking with the query that exists", twoSubs.Pending.Contains("PSSWL ?"));

        // The switch's answer arrives first and must not settle the pending level.
        twoSubs.SetSubwoofer(48);
        Feed(twoSubs, "PSSWL ON", "PSSWL 48", "PSSWL2 525");
        Check("a level is confirmed by the level, not the switch",
            twoSubs.Statuses.All(s => s.Outcome == CommandOutcome.Confirmed));

        // The dialogue level has the same switch in front of it on that unit.
        Check("no dialogue switch unless the receiver mentions one", client.State.Audio.DialogAdjust is null);
        Feed(twoSubs, "PSDIL OFF", "PSDIL 50");
        Check("dialogue level switch", twoSubs.State.Audio.DialogAdjust == false);
        Check("dialogue level beside the switch", twoSubs.State.Audio.Dialog == 50);
        Check("dialogue switch command",
            Sent(twoSubs, () => twoSubs.SetDialogAdjust(true)) == "PSDIL ON");
        Feed(twoSubs, "PSDIL OFF", "PSDIL 50");
        twoSubs.SettlePending();
        Check("a refused dialogue switch is reported and put back",
            twoSubs.LastFailure?.Label == "Dialogue level adjust" && twoSubs.State.Audio.DialogAdjust == false);
        twoSubs.ClearStatuses();

        // Movie is a button, not a mode: the receiver answers with what it picked.
        twoSubs.SetSoundMode("MOVIE");
        Feed(twoSubs, "MSDOLBY SURROUND");
        Check("the receiver's pick for Movie counts as taken",
            twoSubs.LastFailure is null && twoSubs.State.SoundMode == "DOLBY SURROUND");
        twoSubs.SetSoundMode("DOLBY DIGITAL");
        Feed(twoSubs, "MSDOLBY SURROUND");
        Check("Dolby takes any Dolby mode", twoSubs.LastFailure is null);
        twoSubs.SetSoundMode("DTS SURROUND");
        Feed(twoSubs, "MSDOLBY SURROUND");
        twoSubs.SettlePending();
        Check("DTS answered with Dolby is still a refusal", twoSubs.LastFailure?.Label == "Sound mode");
        twoSubs.SetSoundMode("STEREO");
        Feed(twoSubs, "MSDOLBY SURROUND");
        twoSubs.SettlePending();
        Check("a named mode must come back as itself", twoSubs.LastFailure?.Label == "Sound mode");
        twoSubs.ClearStatuses();

        // That unit spells the restorer's strengths HI/MED/LOW, and answers video
        // select with a switch line before the source.
        twoSubs.ClearPending();
        twoSubs.SetRestorer("MODE3");
        Check("restorer is sent in both spellings",
            twoSubs.Pending.Contains("PSRSTR LOW") && twoSubs.Pending.Contains("PSRSTR MODE3"));
        Feed(twoSubs, "PSRSTR LOW");
        Check("and either answer confirms it",
            twoSubs.LastFailure is null && twoSubs.State.Audio.Restorer == "MODE3");
        twoSubs.SetVideoSelect("DVD");
        Feed(twoSubs, "SVON", "SVDVD");
        Check("video select is confirmed by the source, not the switch",
            twoSubs.LastFailure is null && twoSubs.State.System.VideoSelect == "DVD");
        Check("the switch is remembered", twoSubs.State.System.VideoSelectSwitch);
        twoSubs.ClearStatuses();

        // A setting the receiver turns down is remembered as unavailable until the
        // sound mode or the input changes, when the rules change with it.
        Feed(twoSubs, "MSSTEREO", "SSSMG MOV", "PSDRC OFF", "PSMULTEQ:OFF");
        Check("the mode button in force", twoSubs.State.SoundModeGroup == "MOV");
        Check("nothing is unavailable to begin with", !twoSubs.Refused("PS:MULTEQ"));
        twoSubs.SetMultEq("AUDYSSEY");
        Feed(twoSubs, "PSMULTEQ:OFF");
        Check("a different answer is given time to change", !twoSubs.Refused("PS:MULTEQ"));
        twoSubs.SettlePending();
        Check("a refused setting is remembered", twoSubs.Refused("PS:MULTEQ"));
        Feed(twoSubs, "MSSTEREO");
        Check("the same mode again changes nothing", twoSubs.Refused("PS:MULTEQ"));
        twoSubs.ClearPending();
        Feed(twoSubs, "MSDOLBY SURROUND");
        Check("a new sound mode forgets it", !twoSubs.Refused("PS:MULTEQ"));
        Check("and the surround parameters are asked for again",
            twoSubs.Parameter("DRC") is null && twoSubs.Pending.Contains("PSDRC ?"));
        twoSubs.SetMultEq("AUDYSSEY");
        Feed(twoSubs, "PSMULTEQ:OFF");
        twoSubs.SetMultEq("AUDYSSEY");
        Feed(twoSubs, "PSMULTEQ:AUDYSSEY");
        Check("a setting that takes is available again", !twoSubs.Refused("PS:MULTEQ"));
        twoSubs.SetMultEq("FLAT");
        Feed(twoSubs, "PSMULTEQ:AUDYSSEY", "SITV", "SICD");
        Check("a new input forgets it too", !twoSubs.Refused("PS:MULTEQ"));
        twoSubs.SetMultEq("FLAT");
        Feed(twoSubs, "PSMULTEQ:AUDYSSEY");
        twoSubs.SetSoundMode("DIRECT");
        Feed(twoSubs, "MSDIRECT");
        Check("so does a mode chosen in the app", !twoSubs.Refused("PS:MULTEQ"));

        // Dragging a slider: the answers to the first steps arrive after the last
        // one was asked for, and must not read as the receiver refusing it.
        twoSubs.SettlePending();
        twoSubs.ClearStatuses();
        twoSubs.SetChannelLevel("SW2", 50.5);
        twoSubs.SetChannelLevel("SW2", 54.5);
        Feed(twoSubs, "CVSW2 505");
        Check("an answer to an earlier step is not a refusal",
            twoSubs.LastFailure is null && !twoSubs.Refused("CV:SW2"));
        Feed(twoSubs, "CVSW2 545");
        twoSubs.SettlePending();
        Check("and the last step settles it",
            twoSubs.LastFailure is null && !twoSubs.Refused("CV:SW2") && twoSubs.State.Audio.Channels["SW2"] == 54.5);
        twoSubs.SetChannelLevel("SW2", 56);
        Feed(twoSubs, "CVSW2 545");
        twoSubs.SettlePending();
        Check("a level that stays put is still reported",
            twoSubs.LastFailure?.Actual == "545" && twoSubs.Refused("CV:SW2"));
        twoSubs.Refresh();
        twoSubs.ClearStatuses();
        twoSubs.ClearPending();
        Check("dynamic eq", client.State.Audio.DynamicEq == true);
        Check("dynamic volume", client.State.Audio.DynamicVolume == "MED");
        Check("multeq", client.State.Audio.MultEq == "FLAT");
        Check("restorer", client.State.Audio.Restorer == "MODE2");
        Check("tone control", client.State.Audio.ToneControl == true);

        // Cinema EQ is the one parameter whose value is glued to its key.
        Check("cinema eq", client.Parameter("CINEMA EQ.") == "ON");
        Check("loudness management", client.Parameter("LOM") == "OFF");
        Check("dynamic compression", client.Parameter("DRC") == "HI");

        Check("channel trim", client.State.Audio.Channels["FL"] == 50);
        Check("channel half step", client.State.Audio.Channels["C"] == 50.5);
        Check("CVEND is not a channel", !client.State.Audio.Channels.ContainsKey("END"));
        Check("sleep timer", client.State.SleepMinutes == 60);

        Feed(client, "SLPOFF");
        Check("sleep off", client.State.SleepMinutes is null);
    }

    private static void SystemParsing()
    {
        var client = NewClient();
        Feed(client, "ECOAUTO", "DIM DAR", "STBY30M", "VSMONI2", "VSAUDIO TV", "SVSOURCE",
                     "TFAN09790", "TPAN03", "MNMEN ON");

        Check("eco", client.State.System.Eco == "AUTO");
        Check("dimmer", client.State.System.Dimmer == "DAR");
        Check("auto standby", client.State.System.AutoStandby == "30M");
        Check("monitor out", client.State.System.MonitorOut == "2");
        Check("hdmi audio", client.State.System.HdmiAudio == "TV");
        Check("video select", client.State.System.VideoSelect == "SOURCE");
        Check("tuner frequency", client.State.System.TunerFrequency == 97.90);
        Check("tuner preset", client.State.System.TunerPreset == 3);
        Check("menu open", client.State.MenuOpen);
    }

    private static void CommandEncoding()
    {
        var client = NewClient();
        client.Config.Settings.MaxVolume = 98;
        client.Config.Settings.ConfirmAbove = null;

        Feed(client, "PWON", "ZMON", "MVMAX 98");

        Check("half-step volume encodes as three digits",
            Sent(client, () => client.SetZoneVolume(1, 45.5)) == "MV455");
        Check("whole volume encodes as two digits",
            Sent(client, () => client.SetZoneVolume(1, 45)) == "MV45");
        Check("zone 2 volume has no MV prefix",
            Sent(client, () => client.SetZoneVolume(2, 30)) == "Z230");
        Check("zone 2 source",
            Sent(client, () => client.SetZoneSource(2, "BD")) == "Z2BD");
        Check("bass command",
            Sent(client, () => client.SetBass(56)) == "PSBAS 56");
        Check("sound mode command",
            Sent(client, () => client.SetSoundMode("STEREO")) == "MSSTEREO");

        // The ceiling must hold even when asked for more.
        client.Config.Settings.MaxVolume = 70;
        Check("volume ceiling holds",
            Sent(client, () => client.SetZoneVolume(1, 90)) == "MV70");

        Check("sleep encodes three digits",
            Sent(client, () => client.SetSleep(30)) == "SLP030");
        Check("sleep off",
            Sent(client, () => client.SetSleep(null)) == "SLPOFF");

        // Every setting change must be followed by a query, or nothing can be verified.
        client.ClearPending();
        client.SetDynamicEq(true);
        Check("a change is followed by its query",
            client.Pending.Count == 2 && client.Pending[0] == "PSDYNEQ ON" && client.Pending[1] == "PSDYNEQ ?");

        // Zone 2 has no half steps.
        Check("zone 2 volume rounds to whole steps",
            Sent(client, () => client.SetZoneVolume(2, 30.5)) is "Z230" or "Z231");

        // A drag: the receiver answers each position late, after the user has moved on.
        client.ClearPending();
        Feed(client, "MV40");
        client.SetZoneVolume(1, 41);
        client.SetZoneVolume(1, 45);
        Check("a drag coalesces to its latest position",
            client.Pending.Count(c => c.StartsWith("MV") && c != "MV?") == 1 && client.Pending.Contains("MV45"));
        Feed(client, "MV41");
        Check("a late echo doesn't pull the slider back", client.State.Main.Volume == 45);
        Feed(client, "MV45");
        Check("the echo of the target settles it", client.State.Main.Volume == 45);
        Feed(client, "MV30");
        Check("a change made elsewhere still shows", client.State.Main.Volume == 30);

        // Stepping from a known volume is an absolute target, so taps coalesce too.
        client.ClearPending();
        client.StepZoneVolume(1, 1);
        client.StepZoneVolume(1, 1);
        Check("two taps send one absolute volume", client.Pending.Contains("MV31") && !client.Pending.Contains("MVUP"));
    }

    private static void GraphicEqPayloads()
    {
        var state = new GraphicEqState { Channel = "Front", Backend = GraphicEqBackend.AjaxConfig };
        state.Bands["63"] = 2.5;
        state.Bands["1k"] = -3;
        state.Bands["16k"] = 0;

        var ajax = GraphicEqClient.BuildAdjustEq(state);
        Check("eq sends tenths of a dB", ajax.Contains("<Eq63Hz>25</Eq63Hz>"));
        Check("eq sends negative tenths", ajax.Contains("<Eq1kHz>-30</Eq1kHz>"));
        Check("eq carries the channel", ajax.Contains("<Channel>Front</Channel>"));

        var legacy = new GraphicEqState
        {
            Backend = GraphicEqBackend.LegacyAsp,
            SpeakerSelection = "LRS",
            Channel = "FRO",
        };
        legacy.Bands["63"] = 5;
        legacy.Bands["125"] = 2.5;

        var form = GraphicEqClient.BuildLegacyForm(legacy, enabled: true, submit: "setAdjustEQ");
        Check("legacy form sends decimal dB", form.Contains("textGEQ63=5.0"));
        Check("legacy form half step", form.Contains("textGEQ125=2.5"));
        Check("legacy form marks the submit", form.Contains("setAdjustEQ=Set"));
        Check("legacy form leaves others off", form.Contains("setGEQSetDefaults=off"));
        Check("legacy form carries the selection", form.Contains("listGEQSpSelection=LRS"));
    }

    private static void SetupApiParsing()
    {
        // The Information document, as an AVR-X-series unit actually returns it.
        var information = XDocument.Parse("""
            <Information>
              <Audio><SoundMode>Stereo</SoundMode><InputSignal>PCM</InputSignal><Format>2.0</Format></Audio>
              <Video mode="monitor">
                <HDMISignalInfo><Resolution>4K60</Resolution><HDR>HDR10</HDR>
                  <ColorSpace>YCbCr422</ColorSpace><PixelDepth>--- -&gt; ---</PixelDepth></HDMISignalInfo>
                <HDMIMonitor1><Interface>HDMI</Interface><HDR>HDR10/Dolby Vision/HLG</HDR>
                  <Resolutions><Value>1080p</Value><Value>4K</Value></Resolutions></HDMIMonitor1>
              </Video>
              <Zone><MainZone><SelectSource>TV Audio</SelectSource></MainZone>
                <Zone2><SelectSource>CBL/SAT</SelectSource><Volume>2dB</Volume></Zone2></Zone>
              <Firmware><Version>1700-9165-7071-9031</Version><DTSVersion>3.90.50.00</DTSVersion></Firmware>
            </Information>
            """);

        var info = new ReceiverInfo();
        Check("information parsed", ReceiverInfoReader.Parse(information, info));
        Check("sound mode", info.SoundMode == "Stereo");
        Check("resolution", info.Resolution == "4K60");
        Check("empty fields are dropped", info.PixelDepth is null);
        Check("padded audio format is dropped", ReceiverInfo.Clean(" / /.0") is null);
        Check("real audio format is kept", ReceiverInfo.Clean("2.0") == "2.0");
        Check("dashed video field is dropped", ReceiverInfo.Clean(" ---  ->  --- ") is null);
        Check("monitor resolutions", info.MonitorResolutions.Count == 2);
        Check("zone 2 source", info.Zone2Source == "CBL/SAT");
        Check("firmware version", info.FirmwareVersion == "1700-9165-7071-9031");

        // A setting whose choices are a list of named alternatives: the receiver wants
        // the position back, not the text.
        var hdmi = XDocument.Parse("""
            <HDMISetup>
              <HDMIAudioOut display="2" gray="1">1</HDMIAudioOut>
              <VerticalStretch display="1"/>
              <PassThroughSource display="3">
                <Source>5</Source>
                <List><Last>Last</Last><HDMI1>CBL/SAT</HDMI1><HDMI2>DVD</HDMI2>
                  <HDMI3>Blu-ray</HDMI3><HDMI4>Game</HDMI4></List>
              </PassThroughSource>
              <HDMIControl display="3">1</HDMIControl>
            </HDMISetup>
            """);

        var hdmiRows = AjaxConfigClient.Flatten(hdmi);
        var pass = hdmiRows.FirstOrDefault(r => r.Name == "PassThroughSource");
        Check("value and list collapse to one row", pass is not null);
        Check("no stray row for the value element", hdmiRows.All(r => r.Name != "Source"));
        Check("no stray row for the list", hdmiRows.All(r => r.Name != "List"));
        Check("current value read from Source", pass?.Value == "5");
        Check("choices are positional", pass?.Options.Count == 5
            && pass.Options[0].Code == "1" && pass.Options[0].Text == "Last"
            && pass.Options[4].Code == "5" && pass.Options[4].Text == "Game");

        // display of 1 means the setting does not apply to this receiver's setup.
        Check("inapplicable settings are dropped", hdmiRows.All(r => r.Name != "VerticalStretch"));

        // greyed means present but not changeable right now.
        var greyed = hdmiRows.FirstOrDefault(r => r.Name == "HDMIAudioOut");
        Check("greyed settings are shown", greyed is not null);
        Check("greyed settings are not editable", greyed?.Editable == false);

        // Writes, including the indexed form the receiver's own UI uses.
        Check("plain write is the bare tag",
            AjaxConfigClient.BuildWrite("HDMISetup", [], "HDMIControl", null, "2")
                == "<HDMIControl>2</HDMIControl>");
        Check("zone setup write is not wrapped in its root",
            AjaxConfigClient.BuildWrite("ZoneSetup", [], "VolumeLevel", null, "99")
                == "<VolumeLevel>99</VolumeLevel>");
        Check("amp assign keeps its root, as the UI sends it",
            AjaxConfigClient.BuildWrite("AmpAssign", [], "AssignMode", null, "2")
                == "<AmpAssign><AssignMode>2</AssignMode></AmpAssign>");
        Check("ECO's zone timers keep their group",
            AjaxConfigClient.BuildWrite("ECO", ["AutoStandby"], "MainZone", null, "4")
                == "<AutoStandby><MainZone>4</MainZone></AutoStandby>");
        Check("a firmware switch is written as its group",
            AjaxConfigClient.BuildWrite("Firmware", ["AllowUpdate"], "Enable", null, "2")
                == "<AllowUpdate>2</AllowUpdate>");
        Check("a setting beside the switch is written bare",
            AjaxConfigClient.BuildWrite("Firmware", ["AutoUpdate"], "TimeZone", null, "28")
                == "<TimeZone>28</TimeZone>");
        var ecoRows = AjaxConfigClient.Flatten(XDocument.Parse("""
            <ECO><Mode display="3">3</Mode><AutoStandby group="2"><MainZone display="3">4</MainZone></AutoStandby></ECO>
            """));
        Check("a nested row knows its group",
            ecoRows.Single(r => r.Name == "MainZone").Path.SequenceEqual(["AutoStandby"]));
        var sourceRows = AjaxConfigClient.Flatten(XDocument.Parse("""
            <InputAssign><Source index="1"><HDMI>2</HDMI><Digital>1</Digital></Source></InputAssign>
            """));
        Check("an indexed row is not a group",
            sourceRows.All(r => r.Path.Count == 0 && r.Index == "1"));
        Check("indexed write carries the index",
            AjaxConfigClient.BuildWrite("SpeakerConfig", [], "Speaker", "0", "3")
                == "<Speaker index=\"0\">3</Speaker>");
        Check("zone volume level offers Variable",
            AjaxLabels.Choices("general", 4, "VolumeLevel").Any(c => c.Key == "99" && c.Value == "Variable"));
        Check("zone channel trim codes are bare numbers",
            AjaxLabels.Choices("general", 4, "LchLevel").Any(c => c.Key == "0"));

        // Each speaker says what it will accept, and they differ: no centre speaker
        // option for the fronts, yes/no for the subwoofer.
        var speakerDoc = XDocument.Parse("""
            <SpeakerConfig>
              <Speaker index="0"><Value>3</Value><List>2</List><List>3</List></Speaker>
              <Speaker index="1"><Value>1</Value><List>1</List><List>2</List><List>3</List></Speaker>
              <Speaker index="2"><Value>5</Value><List>5</List><List>4</List></Speaker>
            </SpeakerConfig>
            """);

        var speakerRows = AjaxConfigClient.Flatten(speakerDoc);
        Check("one row per speaker", speakerRows.Count == 3);
        Check("front offers two codes", speakerRows[0].Options.Select(o => o.Code).SequenceEqual(["2", "3"]));
        Check("centre offers three codes", speakerRows[1].Options.Select(o => o.Code).SequenceEqual(["1", "2", "3"]));
        Check("subwoofer offers its own codes", speakerRows[2].Options.Select(o => o.Code).SequenceEqual(["5", "4"]));
        Check("speaker rows are editable", speakerRows.All(r => r.Editable));
        Check("centre reads None at code 1",
            AjaxLabels.Value("speakers", 3, "Speaker", "1", "1") == "None");
        Check("front has no None",
            !AjaxLabels.Choices("speakers", 3, "Speaker", "0").Any(c => c.Value == "None"));
        // value first, then the row index
        Check("subwoofer reads Yes at its own code",
            AjaxLabels.Value("speakers", 3, "Speaker", "4", "2") == "Yes");
        Check("subwoofer reads No at its own code",
            AjaxLabels.Value("speakers", 3, "Speaker", "5", "2") == "No");

        // Input assign is a table: settings hang off each <Source index="n">, and a
        // write that lost the index would land on the wrong input.
        var assign = XDocument.Parse("""
            <InputAssign>
              <Source index="1"><Name>CBL/SAT</Name><HDMI display="3">3</HDMI><Digital display="3">1</Digital></Source>
              <Source index="2"><Name>DVD</Name><HDMI display="3">4</HDMI><Digital display="3">1</Digital></Source>
            </InputAssign>
            """);

        var assignRows = AjaxConfigClient.Flatten(assign);
        var hdmiCells = assignRows.Where(r => r.Name == "HDMI").ToList();
        Check("a cell per input", hdmiCells.Count == 2);
        Check("cells inherit their input's index",
            hdmiCells[0].Index == "1" && hdmiCells[1].Index == "2");
        Check("inputs are named apart",
            AjaxLabels.Label("inputs", 2, "HDMI", "1", "") != AjaxLabels.Label("inputs", 2, "HDMI", "2", ""));
        // The harvested label of an input-assign cell is the row it sits in, so a
        // column heading taken from it would read "CBL/SAT" across the whole table.
        Check("a column heading is not a row name",
            AjaxLabels.Label("inputs", 2, "HDMI", "1", "") == "CBL/SAT"
            && SetupBrowser.ColumnHeading("HDMI") == "HDMI");
        Check("a run-together heading is split",
            SetupBrowser.ColumnHeading("SpeakerPreset") == "Speaker Preset");
        Check("an acronym stays whole",
            SetupBrowser.ColumnHeading("HDMIZone") == "HDMI Zone");

        // The source's own name is the row heading, not a sixth setting.
        Check("the name column is the row heading",
            SetupBrowser.HeadingColumnOf(assignRows) == "Name");
        Check("a settings column is not mistaken for it",
            SetupBrowser.HeadingColumnOf(assignRows) != "HDMI");

        // Two rows that happen to read alike are settings, not names.
        var sameName = AjaxConfigClient.Flatten(XDocument.Parse("""
            <InputAssign>
              <Source index="1"><Name>CBL/SAT</Name><HDMI display="3">3</HDMI><Mode display="3">1</Mode></Source>
              <Source index="2"><Name>CBL/SAT</Name><HDMI display="3">4</HDMI><Mode display="3">1</Mode></Source>
            </InputAssign>
            """));
        Check("repeated names are not a heading",
            SetupBrowser.HeadingColumnOf(sameName) is null);

        // A row the harvest never saw must not borrow the first row's name.
        Check("an unharvested row keeps its index",
            AjaxLabels.RowName("inputs", 2, "HDMI", "6") is null);
        Check("a harvested row is still named",
            AjaxLabels.RowName("inputs", 2, "HDMI", "2") == "DVD");

        // The SelectionList at the end of input assign is the vocabulary, not a row.
        var withVocabulary = AjaxConfigClient.Flatten(XDocument.Parse("""
            <InputAssign>
              <Source index="1"><Name>CBL/SAT</Name><HDMI display="3">3</HDMI></Source>
              <Source index="2"><Name>DVD</Name><HDMI display="3">4</HDMI></Source>
              <SelectionList>
                <HDMI><List><Item index="1">-</Item><Item index="3">1</Item><Item index="4">2</Item></List></HDMI>
              </SelectionList>
            </InputAssign>
            """));
        Check("the vocabulary is not a row",
            withVocabulary.All(r => r.Index is null or "1" or "2"));
        Check("the vocabulary is not a column",
            withVocabulary.All(r => r.Name != "Item"));
        var hdmiCell = withVocabulary.First(r => r.Name == "HDMI");
        Check("a cell takes the published codes",
            hdmiCell.Options.Select(o => o.Code).SequenceEqual(new[] { "1", "3", "4" }));
        Check("a code keeps the receiver's own word for it",
            hdmiCell.Options.Single(o => o.Code == "3").Text == "1");

        // A row can sit on a code the receiver leaves off its own list.
        var offList = AjaxConfigClient.Flatten(XDocument.Parse("""
            <InputAssign>
              <Source index="1"><Name>CBL/SAT</Name><HDMI display="3">3</HDMI></Source>
              <Source index="6"><Name>TV Audio</Name><HDMI display="2">2</HDMI></Source>
              <SelectionList>
                <HDMI><List><Item index="1">-</Item><Item index="3">1</Item></List></HDMI>
              </SelectionList>
            </InputAssign>
            """));
        var odd = offList.First(r => r.Index == "6" && r.Name == "HDMI");
        Check("an off-list value is still read",
            odd.Value == "2" && odd.Options.All(o => o.Code != "2"));

        // Crossovers publishes the values it will accept, so those rows are editable.
        var crossovers = XDocument.Parse("""
            <Crossovers mode="normal">
              <SpeakerPreset display="1"/>
              <Selection display="3">2</Selection>
              <All display="2">250</All>
              <List><Speaker index="0" display="2">40</Speaker><Speaker index="2" display="3">150</Speaker></List>
              <SelectableValue><List><Item>40</Item><Item>60</Item><Item>80</Item></List></SelectableValue>
            </Crossovers>
            """);

        var rows = AjaxConfigClient.Flatten(crossovers);
        var speakers = rows.Where(r => r.Name == "Speaker").ToList();
        Check("crossover rows found", speakers.Count == 2);
        Check("crossover value", speakers[0].Value == "40");
        Check("crossover offers the shared choices", speakers[0].Options.Count == 3);
        Check("crossover keeps its index", speakers[0].Index == "0" && speakers[1].Index == "2");

        // display marks which controls are live: this document has the selection on
        // All, so the individual speaker at index 0 is shown but greyed, while the
        // one at index 2 can be changed. Reading 2 as changeable offered an edit the
        // receiver had already refused.
        Check("a greyed crossover is not editable", !speakers[0].Editable);
        Check("and a live one is", speakers[1].Editable);
        Check("the All row is greyed with it",
            rows.Single(r => r.Name == "All").Locked);
        Check("while the selection itself stays live",
            !rows.Single(r => r.Name == "Selection").Locked);

        // Distances and level trims are numbers the receiver states rather than lists
        // it offers. They are settings all the same, and rendered as facts they
        // looked like something the app had given up on.
        var distances = AjaxConfigClient.Flatten(XDocument.Parse("""
            <Distances mode="normal"><Unit>1</Unit><Step>1</Step>
              <List><Speaker index="0" display="3">266</Speaker><Speaker index="1" display="2">271</Speaker></List>
            </Distances>
            """));
        var live = distances.Single(r => r.Name == "Speaker" && r.Index == "0");
        Check("a distance is a number", live.IsNumeric && live.Value == "266");
        Check("with no list to choose from", !live.HasOptions);
        Check("a greyed distance is not offered",
            distances.Single(r => r.Name == "Speaker" && r.Index == "1").Locked);
        Check("a negative trim is still a number",
            AjaxConfigClient.Flatten(XDocument.Parse("""
                <Levels><List><Speaker index="4" display="3">-30</Speaker></List></Levels>
                """)).Single(r => r.Name == "Speaker").IsNumeric);
        Check("a word is not a number",
            !AjaxConfigClient.Flatten(XDocument.Parse("""
                <X><Firmware display="3">1.2.3a</Firmware></X>
                """)).Single(r => r.Name == "Firmware").IsNumeric);

        // A document with no published choices must stay read-only.
        var zone = XDocument.Parse("""
            <ZoneSetup index="2"><Treble display="3">0</Treble><VolumeLevel display="3">82</VolumeLevel></ZoneSetup>
            """);
        var zoneRows = AjaxConfigClient.Flatten(zone);
        Check("values with no published choices are read-only", zoneRows.All(r => !r.Editable));
        Check("value read", zoneRows.Any(r => r.Name == "VolumeLevel" && r.Value == "82"));
    }

    private static void LabelTable()
    {
        // Harvested from the receiver's own setup UI, so codes read as words.
        Check("a known code reads as a word",
            AjaxLabels.Value("video", 3, "HDMIControl", "1") == "On");
        Check("an unknown code is left alone",
            AjaxLabels.Value("video", 3, "HDMIControl", "99") == "99");
        Check("an unknown field falls back to the tag",
            AjaxLabels.Label("video", 3, "NoSuchTag", null, "NoSuchTag") == "NoSuchTag");
        Check("indexed rows are named",
            AjaxLabels.Label("speakers", 3, "Speaker", "0", "Speaker 0").Length > 0);
        Check("choices come back for a known field",
            AjaxLabels.Choices("video", 3, "HDMIControl").Count == 2);
    }

    /// <summary>
    /// The HTTP API's own decisions. What it then does to the receiver is the same
    /// client code the checks above already cover.
    /// </summary>
    private static void HttpApi()
    {
        Check("on switches on", RemoteApi.Switch("on", false) == true);
        Check("a switch ignores case and padding", RemoteApi.Switch(" False ", true) == false);
        Check("toggle turns an on state off", RemoteApi.Switch("toggle", true) == false);
        Check("toggle turns an off state on", RemoteApi.Switch("toggle", false) == true);
        Check("toggling a state not yet reported turns it on", RemoteApi.Switch("toggle", null) == true);
        Check("a switch that is none of them is refused", RemoteApi.Switch("maybe", true) is null);
        Check("a missing switch is refused", RemoteApi.Switch(null, true) is null);

        Check("a request with no origin is a script, and allowed",
            RemoteApi.SameOrigin(null, "10.0.1.5:5080"));
        Check("the app's own pages are allowed",
            RemoteApi.SameOrigin("http://10.0.1.5:5080", "10.0.1.5:5080"));
        Check("another site is refused",
            !RemoteApi.SameOrigin("https://example.com", "10.0.1.5:5080"));
        Check("the same host on another port is refused",
            !RemoteApi.SameOrigin("http://10.0.1.5:8080", "10.0.1.5:5080"));
        Check("an origin that is not a URL is refused",
            !RemoteApi.SameOrigin("null", "10.0.1.5:5080"));

        var living = NewClient();
        living.Config.SetName("Living Room");
        var den = NewClient();
        den.Config.SetName("Den");
        DenonClient[] both = [living, den];

        Check("a receiver is found by id", RemoteApi.Find(both, den.Config.Id) == den);
        Check("a receiver is found by name, whatever the case", RemoteApi.Find(both, "living room") == living);
        Check("an unknown receiver is not found", RemoteApi.Find(both, "kitchen") is null);

        SourceOption[] sources = [new("SAT/CBL", "Apple TV"), new("BD", "Blu-ray")];
        Check("an input is found by code", RemoteApi.Source(sources, "bd")?.Code == "BD");
        Check("an input is found by the name the receiver gave it", RemoteApi.Source(sources, "apple tv")?.Code == "SAT/CBL");
        Check("an unknown input is not found", RemoteApi.Source(sources, "PHONO") is null);

        living.Config.Settings.MaxVolume = 60;
        Feed(living, "PWON", "ZMON", "MVMAX 98", "MV455", "MUOFF", "SIBD", "MSSTEREO", "Z2ON", "Z230");

        var scene = new Scene { Id = "abc", Name = "Movie night", ReceiverId = living.Config.Id };
        var described = RemoteApi.Describe(living, [scene]);
        var main = described.Zones[0];

        Check("the API reports the main zone as the receiver left it",
            main is { Zone: 1, Power: true, Volume: 45.5, Mute: false, Source: "BD" });
        Check("the API names the input as well as coding it", main.SourceName == "Blu-ray");
        Check("the API reports the sound mode", described.SoundMode == "STEREO");
        Check("the API reports the ceiling in force", described.MaxVolume == 60);
        Check("the API lists this receiver's scenes", described.Scenes is [{ Id: "abc", Name: "Movie night" }]);
        Check("the API offers four Quick Selects", described.QuickSelects.Count == 4);

        // The ceiling is the client's, so a script is held to it like a slider is.
        Check("a volume over the ceiling is capped, however it was asked for",
            Sent(living, () => living.SetZoneVolume(1, 90)) == "MV60");

        Check("nothing is playing on a receiver with no network player", described.Playing is null);

        // What is playing, from a HEOS unit: it says so outright.
        var heos = new HeosState
        {
            Connected = true, SelectedIsHost = true, PlayState = "play",
            Song = "Teardrop", Artist = "Massive Attack", Album = "Mezzanine", Station = "Spotify",
        };
        var track = Playback.FromHeos(heos, powered: true, art: "/art");
        Check("a HEOS track is reported with its state",
            track is { Title: "Teardrop", Artist: "Massive Attack", Album: "Mezzanine", State: "playing", Art: "/art" });
        Check("the service is named beside a song", track?.Service == "Spotify");
        heos.PlayState = "pause";
        Check("a paused track is still what is playing", Playback.FromHeos(heos, true, null)?.State == "paused");
        heos.PlayState = "stop";
        Check("a stopped player is playing nothing", Playback.FromHeos(heos, true, null) is null);
        heos.PlayState = "play";
        Check("nor is a receiver in standby", Playback.FromHeos(heos, powered: false, null) is null);
        heos.SelectedIsHost = false;
        Check("another player steered through this one is not this receiver's music",
            Playback.FromHeos(heos, true, null) is null);
        heos.SelectedIsHost = true;
        heos.Song = null;
        Check("a radio station stands in for the title",
            Playback.FromHeos(heos, true, null) is { Title: "Spotify", Service: null });

        // And from a pre-HEOS one, which only describes its screen.
        var screen = new NetAudioState { Known = true, Service = "Spotify" };
        screen.Lines.AddRange(["Now Playing", "Out In The Night", "Arvid Nero", "", "Little White Dove"]);
        var read = Playback.FromScreen(screen, ["NET"], "/art");
        Check("a playing screen is read as a track",
            read is { Title: "Out In The Night", Artist: "Arvid Nero", Album: "Little White Dove", Service: "Spotify" });
        Check("that player does not say whether it is paused", read?.State is null);
        Check("the screen's last track is not playing once the input is the TV",
            Playback.FromScreen(screen, ["TV"], null) is null);
        Check("nor with every zone off", Playback.FromScreen(screen, [], null) is null);
        Check("a second zone on a network input counts",
            Playback.FromScreen(screen, ["TV", "IRADIO"], null) is not null);
        screen.Lines[0] = "Playlists";
        Check("a menu is not a track", Playback.FromScreen(screen, ["NET"], null) is null);

        Check("a cover's tag is short and stable",
            Playback.Tag("http://10.0.1.5/art.jpg") is { Length: 12 } tag && tag == Playback.Tag("http://10.0.1.5/art.jpg"));
        Check("another cover has another tag", Playback.Tag("a") != Playback.Tag("b"));

        Check("a JPEG is known by its first bytes", Art.Kind([0xFF, 0xD8, 0xFF, 0xE0]) == "image/jpeg");
        Check("a PNG too", Art.Kind([0x89, 0x50, 0x4E, 0x47, 0x0D]) == "image/png");
        Check("an error page is not a picture", Art.Kind("<html>"u8) is null);

        Check("an event is a name and one line of data",
            ApiEvents.Format("receiver", "{\"id\":\"x\"}") == "event: receiver\ndata: {\"id\":\"x\"}\n\n");

        // Following along is counted, so the pre-HEOS player is only asked while someone is.
        var watch = living.WatchPlayback();
        watch.Dispose();
        watch.Dispose();
        using (living.WatchPlayback()) { }
        Check("the network inputs are the ones worth asking the player about", !Playback.Listening(living));
        Feed(living, "SINET");
        Check("and a network input is", Playback.Listening(living));
    }

    /// <summary>
    /// Scenes are raw commands, which is how one used to walk straight past the
    /// volume ceiling - and why what a scene contains has to be read back out of it.
    /// </summary>
    private static void Scenes()
    {
        var client = NewClient();
        client.Config.Settings.MaxVolume = 60;
        client.Config.Settings.NightMaxVolume = 40;
        Feed(client, "PWON", "ZMON", "MVMAX 98", "MV455", "MUOFF", "SIBD", "MSSTEREO", "Z2ON", "Z2CD", "Z230");

        Check("a scene volume under the ceiling is left alone", client.Capped("MV45") == "MV45");
        Check("a scene volume over the ceiling is capped", client.Capped("MV70") == "MV60");
        Check("a half-step scene volume over the ceiling is capped", client.Capped("MV605") == "MV60");
        Check("a zone 2 scene volume over the ceiling is capped", client.Capped("Z275") == "Z260");
        Check("a zone 3 scene volume over the ceiling is capped", client.Capped("Z375") == "Z360");
        Check("a zone input is not mistaken for a volume", client.Capped("Z2CD") == "Z2CD");
        Check("zone power is not mistaken for a volume", client.Capped("Z2ON") == "Z2ON");
        Check("the receiver's own maximum report is not a volume", client.Capped("MVMAX 98") == "MVMAX 98");
        Check("a scene's pause is left alone", client.Capped("@DELAY:1200") == "@DELAY:1200");

        var loud = new Scene { Commands = ["ZMON", "SIBD", "MV70", "Z275"] };
        client.ClearPending();
        client.RunScene(loud);
        Check("running a scene caps its volumes and keeps its order",
            client.Pending.SequenceEqual(["ZMON", "SIBD", "MV60", "Z260"]));

        var everything = client.CaptureScene("all");
        Check("a full scene holds input, mode, volume and the other zone",
            everything.Commands.SequenceEqual(["ZMON", "@DELAY:1200", "SIBD", "MSSTEREO", "MV455", "MUOFF", "Z2ON", "Z2CD", "Z230"]));
        Check("a full scene reads back as everything", DenonClient.PartsOf(everything) == SceneParts.All);

        var quiet = client.CaptureScene("no volume", SceneParts.All & ~SceneParts.Volume);
        Check("a scene without volume sets no volume and does not unmute",
            quiet.Commands.SequenceEqual(["ZMON", "@DELAY:1200", "SIBD", "MSSTEREO", "Z2ON", "Z2CD"]));
        Check("a scene without volume reads back without it",
            DenonClient.PartsOf(quiet) == (SceneParts.All & ~SceneParts.Volume));

        var input = client.CaptureScene("input only", SceneParts.Input);
        Check("an input-only scene leaves the other zones alone",
            input.Commands.SequenceEqual(["ZMON", "@DELAY:1200", "SIBD"]));
        Check("an input-only scene reads back as input only", DenonClient.PartsOf(input) == SceneParts.Input);

        Check("a scene is described in words",
            client.DescribeScene(everything) == "Blu-ray · Stereo · volume 45.5 · Zone 2 on");
        Check("a scene that only powers on says so",
            client.DescribeScene(new Scene { Commands = ["ZMON"] }) == "Main zone on");

        client.SetNightMode(true);
        Check("night mode's lower ceiling applies to scenes too", client.Capped("MV55") == "MV40");
        client.SetNightMode(false);

        var file = Path.Combine(Path.GetTempPath(), $"denonremote-scenes-{Guid.NewGuid():n}.json");
        try
        {
            var store = new SceneStore(NullLogger<SceneStore>.Instance, file);
            store.Add(new Scene { Id = "a", ReceiverId = "one", Name = "A" });
            store.Add(new Scene { Id = "x", ReceiverId = "two", Name = "X" });
            store.Add(new Scene { Id = "b", ReceiverId = "one", Name = "B" });
            store.Add(new Scene { Id = "c", ReceiverId = "one", Name = "C" });

            string Order(string receiver) => string.Concat(store.For(receiver).Select(s => s.Id));

            store.Move("c", -1);
            Check("a scene moves up one place", Order("one") == "acb");
            store.Move("c", -1);
            Check("a scene moves past another receiver's scene", Order("one") == "cab");
            store.Move("c", -1);
            Check("the first scene cannot move further up", Order("one") == "cab");
            store.Move("b", 1);
            Check("the last scene cannot move further down", Order("one") == "cab");
            Check("moving scenes leaves the other receiver's alone", Order("two") == "x");

            store.Rename("a", "Evening");
            store.Replace("a", ["ZMON", "SITV"]);

            var reread = new SceneStore(NullLogger<SceneStore>.Instance, file).For("one").First(s => s.Id == "a");
            Check("a renamed scene is saved", reread.Name == "Evening");
            Check("an updated scene is saved with its new commands", reread.Commands.SequenceEqual(["ZMON", "SITV"]));
            Check("the order is saved", string.Concat(new SceneStore(NullLogger<SceneStore>.Instance, file).For("one").Select(s => s.Id)) == "cab");
        }
        finally
        {
            File.Delete(file);
        }
    }

    // ---------------------------------------------------------------- helpers

    private static DenonClient NewClient()
    {
        var probe = new HttpProbe(NullLogger<HttpProbe>.Instance, new AjaxUiReader(NullLogger<AjaxUiReader>.Instance));
        var ajax = new AjaxConfigClient(probe, NullLogger<AjaxConfigClient>.Instance);

        return new DenonClient(
            new ReceiverConfig { Host = "test", Name = "test" },
            new DeviceProfileReader(ajax, NullLogger<DeviceProfileReader>.Instance),
            new GraphicEqClient(probe, NullLogger<GraphicEqClient>.Instance),
            ajax,
            new ReceiverInfoReader(ajax),
            NullLoggerFactory.Instance);
    }

    /// <summary>
    /// The periodic status check: what it asks, when it holds back, how it notices a
    /// connection that died without saying so, and that it stays out of the console.
    /// </summary>
    private static void StatusChecks()
    {
        var client = NewClient();
        Feed(client, "PWON", "ZMON", "MV40", "MUOFF", "SICD", "MSSTEREO");
        client.ClearPending();
        client.ClearLog();

        Check("a status check is not refused on a quiet connection", client.CheckStatus());
        Check("it asks for power, volume, mute, input and mode",
            new[] { "PW?", "ZM?", "MV?", "MU?", "SI?", "MS?" }.All(client.Pending.Contains));
        Check("it leaves out zones the receiver does not have", !client.Pending.Contains("Z3?"));

        Feed(client, "PWON", "ZMON", "MV40", "MUOFF", "SICD", "MSSTEREO");
        Check("answers that say nothing new stay out of the log", client.Log.Count == 0);

        client.ClearPending();
        Check("an answered check allows the next one", client.CheckStatus());
        Feed(client, "PWSTANDBY");
        Check("an answer with news is applied", client.State.Power == false);
        Check("and logged", client.Log.Count == 1 && client.Log[0].Text == "PWSTANDBY");

        client.ClearPending();
        Check("a check goes out", client.CheckStatus());
        client.ClearPending();
        Check("silence since the last check means the connection is dead", !client.CheckStatus());
        Check("and nothing more is asked of it", client.Pending.Count == 0);

        Feed(client, "PWON");
        client.SetZoneMute(1, true);
        var queued = client.Pending.Count;
        Check("a check holds back while a command is under way",
            client.CheckStatus() && client.Pending.Count == queued);

        var zoned = NewClient();
        Feed(zoned, "Z3ON");
        zoned.ClearPending();
        zoned.CheckStatus();
        Check("other zones are asked about once seen",
            zoned.Pending.Contains("Z2?") && zoned.Pending.Contains("Z3MU?"));
    }

    /// <summary>Where settings go when nothing says, and when something does.</summary>
    /// <summary>The setup tab's index: which screens a unit lacks, and where a setting lives.</summary>
    private static void SetupSearch()
    {
        var crossovers = new SetupItem(new ConfigGroup("speakers", 6, "Crossovers"), "Speakers", "Crossovers");
        var hdmi = new SetupItem(new ConfigGroup("video", 3, "HDMI setup"), "Video", "HDMI setup");
        var dirac = new SetupItem(new ConfigGroup("audio", 9, "Dirac Live"), "Audio", "Dirac Live");
        var eco = new SetupItem(new ConfigGroup("general", 2, "ECO"), "General", "ECO");
        SetupItem[] items = [crossovers, hdmi, dirac, eco];

        var index = new SetupIndex();
        Check("nothing is absent before it is read", !index.IsAbsent(dirac.Key) && !index.IsKnown(dirac.Key));
        Check("an unread screen is still found by its name", index.Search(items, "crossover").Single().Item == crossovers);

        var reads = new List<string>();
        index.FillAsync(items, item =>
        {
            reads.Add(item.Label);
            IReadOnlyList<SetupFact>? facts = item.Label switch
            {
                "Crossovers" => [new("Front", "80 Hz"), new("Centre", "100 Hz")],
                "HDMI setup" => [new("HDMI Audio Out", "AVR"), new("HDMI Control", "Off")],
                "ECO" => throw new HttpRequestException("the receiver hung up"),
                _ => [],
            };
            return Task.FromResult(facts);
        }).GetAwaiter().GetResult();

        Check("every screen is read once, in menu order",
            reads.SequenceEqual(["Crossovers", "HDMI setup", "Dirac Live", "ECO"]));
        Check("a screen with nothing in it is absent", index.IsAbsent(dirac.Key));
        Check("a screen that failed to read is not", !index.IsKnown(eco.Key) && !index.IsAbsent(eco.Key));
        Check("the read is over", !index.Filling && index.Known == 3);

        var byValue = index.Search(items, "100 hz");
        Check("a setting is found by what it is set to",
            byValue.Count == 1 && byValue[0].Item == crossovers && byValue[0].Facts.Single().Label == "Centre");
        var byName = index.Search(items, "hdmi");
        Check("a screen matched by name comes back whole", byName.Single().Item == hdmi && byName[0].Facts.Count == 0);
        Check("every word has to match", index.Search(items, "hdmi control").Single().Facts.Single().Value == "Off"
            && index.Search(items, "hdmi crossover").Count == 0);
        Check("the screen's name counts towards a setting's match",
            index.Search(items, "video control").Single().Facts.Single().Label == "HDMI Control");
        Check("a missing screen is left out of the results", index.Search(items, "dirac").Count == 0);
        Check("unless asked for", index.Search(items, "dirac", includeAbsent: true).Single().Item == dirac);
        Check("an empty search finds nothing", index.Search(items, "  ").Count == 0);

        reads.Clear();
        index.FillAsync(items, item => { reads.Add(item.Label); return Task.FromResult<IReadOnlyList<SetupFact>?>([new("Mode", "On")]); })
            .GetAwaiter().GetResult();
        Check("a second pass reads only what is still unknown", reads.SequenceEqual(["ECO"]) && index.Known == 4);

        // The words a screen's rows are indexed under, for a list and for a table.
        var list = SetupBrowser.Facts(new ConfigGroup("general", 2, "ECO"),
            [new ConfigRow("Mode", "Mode", "1", [new ConfigChoice("1", "On"), new ConfigChoice("2", "Off")], null, false)]);
        Check("a list row is indexed by its label and its value in words",
            list.Single().Value == "On");

        var table = SetupBrowser.Facts(new ConfigGroup("inputs", 99, "Test table"),
        [
            new ConfigRow("Name", "Name", "Blu-ray", [], "1", false),
            new ConfigRow("Hdmi", "Hdmi", "3", [new ConfigChoice("3", "HDMI 3")], "1", false),
            new ConfigRow("Digital", "Digital", "0", [new ConfigChoice("0", "None")], "1", false),
            new ConfigRow("Name", "Name", "Game", [], "2", false),
            new ConfigRow("Hdmi", "Hdmi", "4", [new ConfigChoice("4", "HDMI 4")], "2", false),
            new ConfigRow("Digital", "Digital", "0", [new ConfigChoice("0", "None")], "2", false),
        ]);
        Check("a table cell is indexed under its row and its column",
            table.Count == 4 && table.Contains(new SetupFact("Game · Hdmi", "HDMI 4")));

        // Words for a setup row: the table's where it has them, the tag read aloud where not.
        var hdmiSetup = new ConfigGroup("video", 3, "HDMI setup");
        ConfigRow Row(string name, string value, string? label = null, string[]? parents = null, string? index = null) =>
            new(name, label ?? name, value, [], index, false, Parents: parents);

        Check("a tag reads as the phrase it abbreviates",
            SetupWords.Spaced("HDMIAudioOut") == "HDMI Audio Out" && SetupWords.Spaced("Eq63Hz") == "Eq 63 Hz"
            && SetupWords.Spaced("TvDelay") == "Tv Delay");
        Check("a generic leaf takes its group's name",
            SetupWords.Readable("PassThroughSource · Source", "HDMI setup") == "Pass Through Source");
        Check("a bare Value is called what the screen is", SetupWords.Readable("Value", "AirPlay") == "AirPlay");
        Check("a path keeps its groups", SetupWords.Readable("Audio · SoundMode", "Information") == "Audio · Sound Mode");
        Check("a code the UI's constants explain is shown in words",
            SetupWords.Display(hdmiSetup, Row("RCSelect", "1")) == "Power On + Source"
            && SetupWords.Label(hdmiSetup, Row("RCSelect", "1")) == "RC Source Select");
        Check("a code nobody has words for stays a code",
            SetupWords.Display(hdmiSetup, Row("SomethingNew", "7")) == "7"
            && SetupWords.Label(hdmiSetup, Row("SomethingNew", "7", "SomethingNew")) == "Something New");
        Check("words read from the UI's code are not offered as choices",
            SetupWords.Display(hdmiSetup, Row("ARC", "1")) == "On" && SetupWords.Choices(hdmiSetup, Row("ARC", "1")).Count == 0);
        Check("a setting the receiver grades as changeable is",
            SetupWords.Choices(new ConfigGroup("audio", 9, "Audyssey"), Row("DynamicVolume", "4")).Select(c => c.Text)
                .SequenceEqual(["Heavy", "Medium", "Light", "Off"]));
        var graphicEq = new ConfigGroup("audio", 10, "Graphic EQ");
        Check("an Enable is its group's, not the screen's",
            SetupWords.Label(graphicEq, Row("Enable", "2", "Headphone · Enable", ["Headphone"])) == "Headphone EQ"
            && SetupWords.Label(graphicEq, Row("Enable", "1", "Enable")) == "Graphic EQ");
        Check("the UI's bookkeeping is not a setting",
            SetupWords.IsInternal(Row("MaxNumber", "1", parents: ["SubwooferType"]))
            && SetupWords.IsInternal(Row("CharacterMax", "12"))
            && SetupWords.IsInternal(Row("Auto", "1", parents: ["List"]))
            && !SetupWords.IsInternal(Row("Speaker", "266", parents: ["List"], index: "0"))
            && !SetupWords.IsInternal(Row("DynamicEQ", "2")));
        var hidden = SetupBrowser.Facts(new ConfigGroup("inputs", 4, "Hidden sources"),
        [
            Row("Hide", "4", "Source 1 · Hide", index: "1"), Row("Name", "CBL/SAT", "Source 1 · Name", index: "1"),
            Row("Hide", "1", "Source 2 · Hide", index: "2"), Row("Name", "DVD", "Source 2 · Name", index: "2"),
        ]);
        var restorer = AjaxConfigClient.Flatten(XDocument.Parse("<Restorer>1</Restorer>"));
        var restorerScreen = new ConfigGroup("audio", 5, "Restorer");
        Check("a screen that is one bare value is read, and read-only",
            restorer.Single() is { Name: "Restorer", Value: "1", Locked: true }
            && SetupWords.Display(restorerScreen, restorer[0]) == "Off"
            && SetupWords.Meaningful(restorerScreen, restorer, "Restorer").Count == 1);
        var scaler = AjaxConfigClient.Flatten(XDocument.Parse("<HDMIScaler>1</HDMIScaler>"));
        Check("a lone code with no words is a screen the unit lacks",
            SetupWords.Meaningful(new ConfigGroup("video", 13, "HDMI Scaler"), scaler, "HDMIScaler").Count == 0);
        Check("an empty answer is still nothing", AjaxConfigClient.Flatten(XDocument.Parse("<Restorer></Restorer>")).Count == 0);

        var hideScreen = new ConfigGroup("inputs", 4, "Hidden sources");
        var inUse = Row("Hide", "4", "Source 1 · Hide", index: "1");
        Check("a state the receiver reports has a word but is not a choice",
            SetupWords.Display(hideScreen, inUse) == "Show (in use)"
            && SetupWords.Choices(hideScreen, inUse).Select(c => c.Text).SequenceEqual(["Show (in use)", "Show", "Hide"])
            && SetupWords.Choices(hideScreen, Row("Hide", "1", index: "2")).Select(c => c.Text).SequenceEqual(["Show", "Hide"]));

        Check("a row of a named thing is indexed under the thing's name",
            hidden.SequenceEqual([new SetupFact("CBL/SAT", "Show (in use)"), new SetupFact("DVD", "Show")]));
    }

    private static void DataFolder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Check("settings default to the profile", AppPaths.Default(null) == Path.Combine(home, ".denonremote"));
        Check("a blank name is no name", AppPaths.Default("  ") == AppPaths.Default(null));
        Check("a named folder is used as given", AppPaths.Default("/data") == Path.GetFullPath("/data"));
        Check("a relative folder is pinned down", Path.IsPathRooted(AppPaths.Default("settings")));

        var before = AppPaths.Root;
        var parsed = StartupOptions.Parse(["--data", "/srv/denon", "--port", "81"]);
        Check("--data names the folder", AppPaths.Root == Path.GetFullPath("/srv/denon") && parsed.Unknown.Count == 0);
        Check("and the files follow it", AppPaths.Receivers == Path.Combine(AppPaths.Root, "receivers.json"));
        AppPaths.Root = before;

        Check("a container is recognised", StartupOptions.InContainer("true") && StartupOptions.InContainer("1"));
        Check("and its absence", !StartupOptions.InContainer(null) && !StartupOptions.InContainer("false"));
    }

    private static void Feed(DenonClient client, params string[] lines)
    {
        foreach (var line in lines) client.Handle(line);
    }

    /// <summary>Runs an action and returns the command it queued for the receiver.</summary>
    private static string? Sent(DenonClient client, Action action)
    {
        client.ClearPending();
        action();
        return client.Pending.FirstOrDefault();
    }

    /// <summary>
    /// The HEOS command line, fed the shapes its specification documents: what arrives
    /// encoded, who is in which group, and what must not be believed twice.
    /// </summary>
    private static void HeosProtocol()
    {
        Check("special characters survive a round trip",
            HeosClient.Decode(HeosClient.Encode("Rock & Roll = 100%")) == "Rock & Roll = 100%");
        Check("an ampersand is sent as %26", HeosClient.Encode("a&b") == "a%26b");
        Check("a device's %2526 is a literal %26, not an ampersand", HeosClient.Decode("%2526") == "%26");

        var heos = new HeosClient("10.0.0.5", NullLogger<HeosClient>.Instance);

        heos.Handle("""{"heos":{"command":"player/get_players","result":"success","message":""},"payload":[""" +
            """{"name":"Living Room","pid":-100,"gid":-100,"model":"AVR-X2500H","ip":"10.0.0.5"},""" +
            """{"name":"Kitchen","pid":200,"gid":-100,"model":"HEOS 1","ip":"10.0.0.9"},""" +
            """{"name":"Bedroom","pid":300,"model":"HEOS 3","ip":"10.0.0.10"}]}""");

        Check("every player is kept", heos.State.Players.Count == 3);
        Check("the player at this address is the one controlled", heos.State.PlayerId == -100);
        Check("and it is known to be the device itself", heos.State.SelectedIsHost);
        Check("another room is not the device",
            heos.State.Players.First(p => p.Pid == 200).IsHost == false);
        Check("the group is the leader then its followers",
            heos.GroupOfSelected().Select(p => p.Pid).SequenceEqual(new[] { -100, 200 }));

        heos.Handle("""{"heos":{"command":"event/player_volume_changed","message":"pid=200&level=35&mute=on"}}""");
        Check("another room's volume is tracked", heos.State.Players.First(p => p.Pid == 200).Volume == 35);
        Check("and its mute", heos.State.Players.First(p => p.Pid == 200).Muted);
        Check("without touching the selected player's", heos.State.Volume is null);

        Check("the players that share a gid are one group",
            heos.State.Groups.Count == 1 && heos.State.Groups[0].Gid == -100);
        Check("named after its members, leader first",
            heos.State.Groups[0].Name == "Living Room + Kitchen");
        Check("and the lone player forms none",
            heos.State.Groups.All(g => g.Gid != 300));
        Check("the selected player's group is the one it leads",
            heos.SelectedGroupLevels()?.Gid == -100);

        heos.Handle("""{"heos":{"command":"event/group_volume_changed","message":"gid=-100&level=42&mute=on"}}""");
        Check("the group's own level is tracked", heos.State.Groups[0].Volume == 42);
        Check("and its mute", heos.State.Groups[0].Muted);
        Check("without standing in for a member's",
            heos.State.Players.First(p => p.Pid == 200).Volume == 35);

        heos.Handle("""{"heos":{"command":"group/get_mute","result":"success","message":"gid=-100&state=off"}}""");
        Check("a group's mute read says state where the event says mute",
            heos.State.Groups[0].Muted == false && heos.State.Groups[0].Volume == 42);

        heos.Handle("""{"heos":{"command":"event/group_volume_changed","message":"gid=-999&level=5"}}""");
        Check("a group that is not there is ignored", heos.State.Groups.Count == 1);

        heos.Handle("""{"heos":{"command":"player/get_now_playing_media","result":"success","message":"pid=-100"}""" +
            ""","payload":{"type":"song","song":"Rock %26 Roll","artist":"A","sid":4,"qid":1}}""");
        Check("titles are decoded for display", heos.State.Song == "Rock & Roll");
        Check("Spotify has no usable queue", heos.State.QueueUsable == false);

        heos.Handle("""{"heos":{"command":"player/get_now_playing_media","result":"success","message":"pid=-100"}""" +
            ""","payload":{"type":"song","song":"B","sid":1024,"qid":2}}""");
        Check("a local source does", heos.State.QueueUsable);

        heos.Handle("""{"heos":{"command":"event/player_now_playing_progress","message":"pid=-100&cur_pos=61000&duration=240000"}}""");
        Check("progress carries the position", heos.State.PositionMs == 61000 && heos.State.DurationMs == 240000);

        heos.Handle("""{"heos":{"command":"player/get_queue","result":"success","message":"pid=-100&range=0,49"}""" +
            ""","payload":[{"song":"One","artist":"X","qid":1,"mid":"9"},{"song":"Two","artist":"X","qid":2,"mid":"10"}]}""");
        Check("the queue is read", heos.State.Queue.Count == 2 && heos.State.Queue[1].Qid == 2);

        heos.Handle("""{"heos":{"command":"player/play_queue","result":"fail","message":"eid=14&text=cannot play&pid=-100"}}""");
        Check("a refused command is reported in the device's words", heos.State.Error == "cannot play");

        heos.State.Error = null;
        heos.Handle("""{"heos":{"command":"player/get_queue","result":"fail","message":"eid=4&text=Requested data not available."}}""");
        Check("an empty read is not an error", heos.State.Error is null);

        heos.Handle("""{"heos":{"command":"browse/browse","result":"success","message":"command under process"}}""");
        Check("the interim browse answer is ignored", heos.State.Error is null);

        heos.Handle("""{"heos":{"command":"system/check_account","result":"success","message":"signed_in&un=bob@example.com"}}""");
        Check("the signed-in account is read", heos.State.SignedIn == true && heos.State.Account == "bob@example.com");
        heos.Handle("""{"heos":{"command":"event/user_changed","message":"signed_out"}}""");
        Check("and its sign-out", heos.State.SignedIn == false && heos.State.Account is null);

        var lone = new HeosClient("10.0.0.99", NullLogger<HeosClient>.Instance);
        lone.Handle("""{"heos":{"command":"player/get_players","result":"success","message":""},"payload":[""" +
            """{"name":"Den","pid":7,"model":"HEOS 5"}]}""");
        Check("a lone player is the device even without an address", lone.State.SelectedIsHost && lone.State.PlayerId == 7);

        var page = new HeosItem("Local Music", "heos_server", null, null, null, 1024, false, false, null, null);
        Check("a server is browsed into, not played", page.IsSource);
        Check("a song is not a source",
            !new HeosItem("Song", "song", null, null, "5", null, false, true, null, null).IsSource);
    }

    private static void Check(string what, bool ok)
    {
        if (ok) { _passed++; Console.WriteLine($"  ok    {what}"); }
        else Failures.Add(what);
    }
}
