using Godot;
using System.Collections.Generic;
using System.Linq;

// The game's own data files in res:// (the poses and action templates, the strategies, the
// method table, the rackets), read the same way on every build: from the project folder on disk
// when they are there (the editor and the PC, where Pose Lab writes them, and a change shows at
// once), else through Godot from the packed game (an exported build: on an Android phone they
// sit inside the APK, where .NET's own file reading cannot see them).
public static class GameData
{
    // A packed file never changes: one fixed time for it.
    static readonly System.DateTime Packed = new(2000, 1, 1, 0, 0, 0, System.DateTimeKind.Utc);

    static string Disk(string resPath)
    {
        string disk = ProjectSettings.GlobalizePath(resPath);
        return disk == "" || disk.StartsWith("res://") ? null : disk;
    }

    static bool OnDisk(string resPath) => Disk(resPath) is string disk && System.IO.File.Exists(disk);

    public static bool Exists(string resPath) => OnDisk(resPath) || Godot.FileAccess.FileExists(resPath);

    // The file's text ("" when it cannot be read).
    public static string Read(string resPath) =>
        OnDisk(resPath) ? System.IO.File.ReadAllText(Disk(resPath)) : Godot.FileAccess.GetFileAsString(resPath);

    // When the file last changed, to read it again after a change; default: there is none.
    public static System.DateTime Stamp(string resPath) =>
        OnDisk(resPath) ? System.IO.File.GetLastWriteTimeUtc(Disk(resPath))
        : Godot.FileAccess.FileExists(resPath) ? Packed
        : default;

    // The names of the .json files in a folder, without the ending, sorted.
    public static List<string> JsonNames(string folderRes)
    {
        IEnumerable<string> files = Disk(folderRes) is string disk && System.IO.Directory.Exists(disk)
            ? System.IO.Directory.GetFiles(disk, "*.json").Select(System.IO.Path.GetFileName)
            : DirAccess.GetFilesAt(folderRes).Where(f => f.EndsWith(".json"));
        List<string> names = files.Select(f => f[..^".json".Length]).Distinct().ToList();
        names.Sort();
        return names;
    }
}
