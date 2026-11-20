using System.Security.Cryptography;
using System.Text;
namespace DaisyOS.Shell.Apps.Photos;

internal static class PhotoLibraryIndex
{
    private const int Magic = 0x50485332;
    private static string Name(string root, string folder, int sort, bool launch) => Path.Combine(root,
        (launch ? "launch-" : "catalog-") + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder))) + (launch ? "-" + sort : "") + ".bin");
    public static (PhotoFileEntry[] Entries, int Total) Read(string root, string folder, int sort = 0, bool launch = false)
    {
        try
        {
            var file = new FileInfo(Name(root, folder, sort, launch));
            if (!file.Exists || file.Length > 128 * 1024 * 1024) return ([], 0);
            using var reader = new BinaryReader(File.OpenRead(file.FullName));
            if (reader.ReadInt32() != Magic || reader.ReadString() != folder) return ([], 0);
            var total = reader.ReadInt32(); var count = reader.ReadInt32();
            if (count < 0 || count > 1_000_000 || total < count) return ([], 0);
            var entries = new PhotoFileEntry[count];
            for (int i = 0; i < count; i++)
            {
                var path = reader.ReadString(); var length = reader.ReadInt64(); var ticks = reader.ReadInt64();
                if (path.Length > 32768 || !Path.IsPathFullyQualified(path) || length < 0 || ticks < 0) return ([], 0);
                entries[i] = new(path, length, ticks);
            }
            return (entries, total);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return ([], 0); }
    }
    public static void Save(string root, string folder, IReadOnlyList<PhotoFileEntry> entries, int sort = 0, bool launch = false, int? total = null)
    {
        var path = Name(root, folder, sort, launch); var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(root);
            using (var writer = new BinaryWriter(File.Create(temp)))
            {
                writer.Write(Magic); writer.Write(folder); writer.Write(total ?? entries.Count); writer.Write(entries.Count);
                foreach (var entry in entries) { writer.Write(entry.Path); writer.Write(entry.Length); writer.Write(entry.ModifiedTicks); }
            }
            File.Move(temp, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
    }
}
