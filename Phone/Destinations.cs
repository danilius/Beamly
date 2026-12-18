using Android.Content;
using Android.Media;
using Android.OS;
using Android.Provider;
using Beamly;
using Microsoft.Win32.SafeHandles;
using Stream = System.IO.Stream;
using Uri = Android.Net.Uri;

namespace Beamly.Phone;

/// <summary>An archive the phone can write to, list for comparison and read back for Safe to format.</summary>
interface IPhoneArchive : IArchive
{
    /// <summary>Shown under Archive destination, such as "Gallery · Pictures/Beamly".</summary>
    string Label { get; }

    /// <summary>Every file in the archive; Path is relative ("07_04_2026/IMG_1100.CR2"), LocalPath a content URI.</summary>
    IEnumerable<Entry> List(CancellationToken token);

    /// <summary>The same key Describe gave the file when it was downloaded.</summary>
    string Key(Entry archived);
}

static class Content
{
    // Seekable for local providers (needed for the CR2 trailer check); a pipe for some cloud providers.
    public static Stream Open(Context context, Entry archived)
    {
        var uri = Uri.Parse(archived.LocalPath!)!;
        var descriptor = context.ContentResolver!.OpenFileDescriptor(uri, "r")
            ?? throw new IOException($"Cannot read {archived.Path}.");
        return new FileStream(new SafeFileHandle(descriptor.DetachFd(), true), FileAccess.Read);
    }

    public static string Relative(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;
}

/// <summary>A folder the user picked with Android's folder picker (Storage Access Framework).</summary>
sealed class TreeArchive(Context context, Uri tree) : IPhoneArchive
{
    const string Id = "document_id", Name = "_display_name", Mime = "mime_type", Size = "_size", Flags = "flags";
    const string Directory = "vnd.android.document/directory";
    const int SupportsRename = 0x40; // DocumentsContract.Document.FLAG_SUPPORTS_RENAME
    readonly ContentResolver resolver = context.ContentResolver!;
    readonly string root = DocumentsContract.GetTreeDocumentId(tree)!;
    readonly Dictionary<string, string> folders = [];

    public Uri Tree => tree;
    public string Label => root.Contains(':') ? root[(root.IndexOf(':') + 1)..] is { Length: > 0 } path ? path : "Storage root" : root;
    string Prefix => "tree:" + root + "/";
    public string Describe(string folder, string name) => Prefix + Content.Relative(folder, name);
    public string Key(Entry archived) => Prefix + archived.Path;

    Uri Document(string id) => DocumentsContract.BuildDocumentUriUsingTree(tree, id)!;

    IEnumerable<(string id, string name, string mime, long? size)> Children(string parent)
    {
        using var cursor = resolver.Query(DocumentsContract.BuildChildDocumentsUriUsingTree(tree, parent)!,
            [Id, Name, Mime, Size], null, null, null) ?? throw new IOException("Cannot read the archive folder.");
        if (cursor.Extras?.GetBoolean("loading") == true) throw new IOException("The folder is still loading. Try again.");
        var rows = new List<(string, string, string, long?)>();
        while (cursor.MoveToNext())
            rows.Add((cursor.GetString(0)!, cursor.GetString(1)!, cursor.GetString(2) ?? "", cursor.IsNull(3) ? null : cursor.GetLong(3)));
        return rows;
    }

    string? Find(string parent, string name, bool directory) =>
        Children(parent).Where(c => c.name == name && (c.mime == Directory) == directory).Select(c => c.id).FirstOrDefault();

    string? Folder(string folder, bool create)
    {
        if (folder.Length == 0) return root;
        if (folders.TryGetValue(folder, out var known)) return known;
        var id = Find(root, folder, true);
        if (id == null && create) {
            var made = DocumentsContract.CreateDocument(resolver, Document(root), Directory, folder)
                ?? throw new IOException($"Cannot create folder {folder}.");
            id = DocumentsContract.GetDocumentId(made)!;
        }
        if (id != null) folders[folder] = id;
        return id;
    }

    readonly Dictionary<string, HashSet<string>> names = [];

    // Cached per folder so checking a large batch lists each folder once; Commit re-checks directly.
    public bool Exists(string folder, string name)
    {
        if (Folder(folder, false) is not { } id) return false;
        if (!names.TryGetValue(id, out var known))
            names[id] = known = Children(id).Where(c => c.mime != Directory).Select(c => c.name).ToHashSet();
        return known.Contains(name);
    }

    bool ExistsNow(string folder, string name) => Folder(folder, false) is { } id && Find(id, name, false) != null;

    public IPendingFile Create(string folder, string name)
    {
        var parent = Document(Folder(folder, true)!);
        var temp = DocumentsContract.CreateDocument(resolver, parent, "application/octet-stream", $"{name}.{Guid.NewGuid():N}.part")
            ?? throw new IOException($"Cannot create {name} in the archive.");
        if (!CanRename(temp)) {
            // Some providers (often cloud ones) cannot rename: write the final name and delete it on failure.
            DocumentsContract.DeleteDocument(resolver, temp);
            temp = DocumentsContract.CreateDocument(resolver, parent, "application/octet-stream", name)
                ?? throw new IOException($"Cannot create {name} in the archive.");
            return new Pending(this, temp, folder, name, rename: false);
        }
        return new Pending(this, temp, folder, name, rename: true);
    }

    bool CanRename(Uri document)
    {
        using var cursor = resolver.Query(document, [Flags], null, null, null);
        return cursor?.MoveToFirst() == true && (cursor.GetInt(0) & SupportsRename) != 0;
    }

    string DisplayName(Uri document)
    {
        using var cursor = resolver.Query(document, [Name], null, null, null);
        return cursor?.MoveToFirst() == true ? cursor.GetString(0) ?? "" : "";
    }

    sealed class Pending(TreeArchive archive, Uri document, string folder, string name, bool rename) : IPendingFile
    {
        Uri current = document;
        bool committed;
        readonly Stream output = archive.resolver.OpenOutputStream(document, "w") ?? throw new IOException("Cannot write to the archive.");

        public Stream Output => output;

        public string Commit()
        {
            output.Flush();
            output.Dispose();
            if (rename) {
                if (archive.ExistsNow(folder, name)) throw new IOException($"Destination already exists: {archive.Describe(folder, name)}");
                current = DocumentsContract.RenameDocument(archive.resolver, current, name) ?? current;
            }
            // A provider that resolves a clash by renaming ("IMG_1100 (1).CR2") would hide a duplicate.
            if (archive.DisplayName(current) != name)
                throw new IOException($"The archive renamed {name}. Check the folder for an existing copy.");
            committed = true;
            if (archive.Folder(folder, false) is { } id && archive.names.TryGetValue(id, out var known)) known.Add(name);
            return archive.Describe(folder, name);
        }

        public void Dispose()
        {
            output.Dispose();
            if (!committed) try { DocumentsContract.DeleteDocument(archive.resolver, current); } catch (Exception) { }
        }
    }

    public IEnumerable<Entry> List(CancellationToken token)
    {
        var pending = new Stack<(string id, string path)>();
        pending.Push((root, ""));
        var seen = new HashSet<string>();
        while (pending.TryPop(out var dir)) {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(dir.id)) continue;
            foreach (var child in Children(dir.id)) {
                if (child.mime == Directory) pending.Push((child.id, dir.path + child.name + "/"));
                else yield return new(child.name, child.size, dir.path + child.name) { LocalPath = Document(child.id).ToString() };
            }
        }
    }
}

/// <summary>The phone gallery: Pictures/Beamly through MediaStore (Android 10+), or the folder itself on Android 8 and 9.</summary>
sealed class GalleryArchive(Context context) : IPhoneArchive
{
    const string Base = "Pictures/Beamly", Other = "Download/Beamly";
    const string IdColumn = "_id", Name = "_display_name", MimeColumn = "mime_type", RelativePath = "relative_path",
        Pending = "is_pending", SizeColumn = "_size";
    [System.Runtime.Versioning.SupportedOSPlatformGuard("android29.0")]
    static bool Modern => OperatingSystem.IsAndroidVersionAtLeast(29);
    readonly ContentResolver resolver = context.ContentResolver!;

    public string Label => "Gallery · " + Base;
    public string Describe(string folder, string name) => "gallery:" + Content.Relative(folder, name);
    public string Key(Entry archived) => "gallery:" + archived.Path;

    static string MimeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".cr2" => "image/x-canon-cr2",
        ".cr3" => "image/x-canon-cr3",
        ".heic" or ".hif" => "image/heic",
        ".mov" => "video/quicktime",
        ".mp4" => "video/mp4",
        _ => "application/octet-stream"
    };

    // Pictures/ only accepts images and video; anything else goes to Download/Beamly.
    [System.Runtime.Versioning.SupportedOSPlatform("android29.0")]
    static (Uri collection, string root) Place(string mime) =>
        mime.StartsWith("image/") ? (MediaStore.Images.Media.GetContentUri("external_primary")!, Base)
        : mime.StartsWith("video/") ? (MediaStore.Video.Media.GetContentUri("external_primary")!, Base)
        : (MediaStore.Downloads.GetContentUri("external_primary")!, Other);

    [System.Runtime.Versioning.SupportedOSPlatform("android29.0")]
    static IEnumerable<(Uri collection, string root)> Places =>
        [Place("image/jpeg"), Place("video/mp4"), Place("application/octet-stream")];

    static string Folder(string root, string folder) => (folder.Length == 0 ? root : root + "/" + folder) + "/";

    static Java.IO.File LegacyRoot =>
        new(Android.OS.Environment.GetExternalStoragePublicDirectory(Android.OS.Environment.DirectoryPictures), "Beamly");

    public bool Exists(string folder, string name)
    {
        if (!Modern) return new FolderArchive(LegacyRoot.AbsolutePath).Exists(folder, name);
        var (collection, root) = Place(MimeOf(name));
        using var cursor = resolver.Query(collection, [IdColumn], $"{RelativePath}=? AND {Name}=?",
            [Folder(root, folder), name], null);
        return cursor?.Count > 0;
    }

    public IPendingFile Create(string folder, string name)
    {
        if (!Modern) return new Scanned(context, new FolderArchive(LegacyRoot.AbsolutePath).Create(folder, name),
            Path.Combine(LegacyRoot.AbsolutePath, folder, name), Describe(folder, name));
        var mime = MimeOf(name);
        var (collection, root) = Place(mime);
        var values = new ContentValues();
        values.Put(Name, name);
        values.Put(MimeColumn, mime);
        values.Put(RelativePath, Folder(root, folder));
        values.Put(Pending, 1); // Hidden from the gallery until complete.
        var item = resolver.Insert(collection, values) ?? throw new IOException($"Cannot add {name} to the gallery.");
        return new Media(this, item, name, Describe(folder, name));
    }

    sealed class Media(GalleryArchive gallery, Uri item, string name, string location) : IPendingFile
    {
        bool committed;
        readonly Stream output = gallery.resolver.OpenOutputStream(item, "w") ?? throw new IOException("Cannot write to the gallery.");
        public Stream Output => output;

        public string Commit()
        {
            output.Flush();
            output.Dispose();
            var values = new ContentValues();
            values.Put(Pending, 0);
            gallery.resolver.Update(item, values, null, null);
            using var cursor = gallery.resolver.Query(item, [Name], null, null, null);
            // MediaStore resolves a clash by renaming ("IMG_1100 (1).CR2"); treat that as an existing copy.
            if (cursor?.MoveToFirst() != true || cursor.GetString(0) != name)
                throw new IOException($"The gallery already has {name}.");
            committed = true;
            return location;
        }

        public void Dispose()
        {
            output.Dispose();
            if (!committed) try { gallery.resolver.Delete(item, null, null); } catch (Exception) { }
        }
    }

    // Android 8 and 9: a normal folder, announced to the media scanner once complete.
    sealed class Scanned(Context context, IPendingFile file, string path, string location) : IPendingFile
    {
        public Stream Output => file.Output;
        public string Commit()
        {
            file.Commit();
            MediaScannerConnection.ScanFile(context, [path], null, null);
            return location;
        }
        public void Dispose() => file.Dispose();
    }

    public IEnumerable<Entry> List(CancellationToken token)
    {
        if (!Modern) {
            if (!LegacyRoot.Exists()) yield break;
            foreach (var file in Inventory.Local(LegacyRoot.AbsolutePath))
                yield return file with { Path = file.Path.Replace('\\', '/'), LocalPath = Uri.FromFile(new Java.IO.File(file.LocalPath!))!.ToString() };
            yield break;
        }
        foreach (var (collection, root) in Places.DistinctBy(p => p.collection.ToString())) {
            token.ThrowIfCancellationRequested();
            using var cursor = resolver.Query(collection, [IdColumn, Name, SizeColumn, RelativePath],
                $"{RelativePath} LIKE ?", [root + "/%"], null);
            while (cursor?.MoveToNext() == true) {
                var relative = cursor.GetString(3)![(root.Length + 1)..];
                var name = cursor.GetString(1)!;
                yield return new(name, cursor.IsNull(2) ? null : cursor.GetLong(2), relative + name) {
                    LocalPath = ContentUris.WithAppendedId(collection, cursor.GetLong(0)).ToString()
                };
            }
        }
    }
}
