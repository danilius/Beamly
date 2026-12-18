namespace Beamly;

/// <summary>
/// Where downloads go: a Windows folder, an Android picked folder or the Android gallery.
/// Files live in dated folders (dd_MM_yyyy) and are never replaced.
/// </summary>
public interface IArchive
{
    bool Exists(string folder, string name);

    /// <summary>A stable name for the file, used in messages and as its key in the download log.</summary>
    string Describe(string folder, string name);

    /// <summary>Starts a file that only appears under its final name once committed.</summary>
    IPendingFile Create(string folder, string name);
}

/// <summary>A file being written. Dispose without Commit removes it.</summary>
public interface IPendingFile : IDisposable
{
    Stream Output { get; }

    /// <summary>Finishes the file under its final name and returns its location; fails if that name is taken.</summary>
    string Commit();
}

/// <summary>Folder on a file system: writes name.guid.part beside the target and renames it when complete.</summary>
public sealed class FolderArchive(string root) : IArchive
{
    string Target(string folder, string name) => Path.GetFullPath(Path.Combine(root, folder, name));

    public bool Exists(string folder, string name) => File.Exists(Target(folder, name));

    public string Describe(string folder, string name) => Target(folder, name);

    public IPendingFile Create(string folder, string name)
    {
        var target = Target(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        return new Pending(target);
    }

    sealed class Pending : IPendingFile
    {
        readonly string target, temp;
        readonly FileStream stream;
        bool committed;

        public Pending(string target)
        {
            this.target = target;
            temp = target + "." + Guid.NewGuid().ToString("N") + ".part";
            stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }

        public Stream Output => stream;

        public string Commit()
        {
            stream.Flush(true);
            stream.Dispose();
            File.Move(temp, target); // Throws if the target appeared meanwhile; never overwrites.
            committed = true;
            return target;
        }

        public void Dispose()
        {
            stream.Dispose();
            if (!committed) File.Delete(temp);
        }
    }
}
