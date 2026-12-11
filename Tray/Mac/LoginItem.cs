namespace DenonRemote.Tray.Mac;

/// <summary>
/// Start at Login, the way that needs no permission and no signed app: a launch
/// agent, which is a small file in the user's Library naming the program to start.
/// macOS reads it at the next login.
/// </summary>
internal static class LoginItem
{
    private const string Label = "com.github.perkka2.denonremote.tray";

    private static string File => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", Label + ".plist");

    public static bool Enabled
    {
        get => System.IO.File.Exists(File);
        set
        {
            try
            {
                if (value) Write();
                else System.IO.File.Delete(File);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The menu shows what is true afterwards, which is answer enough.
            }
        }
    }

    /// <summary>The file names the program by its path, so it is rewritten if the app has moved.</summary>
    public static void Renew()
    {
        if (!Enabled) return;
        try
        {
            if (!System.IO.File.ReadAllText(File).Contains(Escape(Environment.ProcessPath ?? ""), StringComparison.Ordinal))
                Write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Write()
    {
        if (Environment.ProcessPath is not { } program) return;

        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        System.IO.File.WriteAllText(File, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>Label</key>
                <string>{Label}</string>
                <key>ProgramArguments</key>
                <array>
                    <string>{Escape(program)}</string>
                </array>
                <key>RunAtLoad</key>
                <true/>
                <key>ProcessType</key>
                <string>Interactive</string>
            </dict>
            </plist>

            """);
    }

    private static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}
