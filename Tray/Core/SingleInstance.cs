namespace DenonRemote.Tray;

/// <summary>
/// One tray per person: a second icon would start a second copy of the app and
/// fight the first over it. Held by keeping a file open for as long as the tray runs.
/// </summary>
public static class SingleInstance
{
    private static FileStream? _held;

    public static bool TryAcquire()
    {
        try
        {
            Directory.CreateDirectory(TraySettings.Folder);
            _held = new FileStream(Path.Combine(TraySettings.Folder, "tray.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            // A folder that cannot be written to is no reason not to run.
            return true;
        }
    }
}
