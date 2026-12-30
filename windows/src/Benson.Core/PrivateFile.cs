namespace Benson.Core;

/// <summary>Files that only the user may read.</summary>
internal static class PrivateFile
{
    /// <summary>All of it or nothing: the old file stays when this does not work. False then.</summary>
    internal static bool Write(string file, Action<Stream> write)
    {
        string unfinished = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            MakeFolder(Path.GetDirectoryName(file)!);
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(unfinished, options)) write(stream);
            File.Move(unfinished, file, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(unfinished); }
            catch (Exception gone) when (gone is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    internal static void MakeFolder(string folder)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
