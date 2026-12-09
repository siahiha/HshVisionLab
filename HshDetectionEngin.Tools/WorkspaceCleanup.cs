using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace HshMaintenance
{
    public sealed class CleanupFile
    {
        public string Path;
        public long Bytes;
        public string Group;
    }

    public sealed class CleanupPlan
    {
        public readonly List<CleanupFile> Files = new List<CleanupFile>();
        public readonly List<string> Directories = new List<string>();
        public int SkippedActive;
        public int SkippedLinks;
        public int SkippedApplicationDirectories;
    }

    // Native directory enumeration keeps large workspaces inexpensive to inspect.
    public static class WorkspaceCleanup
    {
        private static readonly HashSet<string> Binary = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".hshmodel", ".onnx", ".pt", ".pth", ".dll", ".exe", ".pdb", ".so", ".dylib", ".aar", ".pyd", ".pyc", ".nupkg", ".a", ".lib", ".exp" };
        private static readonly HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "settings.json", "service-settings.json", "parking.json", "history-archive.json", "desktop-events.json", "desktop-automation.json", "desktop-invocation-logs.json", "customers.json", "results.json" };
        private static readonly Regex ProtectedDirectory = new Regex(@"^(database|media|config|license|licensearchive|desktop-event-artifacts|test-results|backups|migration-backup.*)$", RegexOptions.IgnoreCase);
        private static readonly Regex ProtectedFile = new Regex(@"(\.(db|sqlite|sqlite3)(-wal|-shm|-journal)?$|\.hshlic$|\.pem$|\.key$|\.crt$|\.pfx$|\.p12$|^secrets.*\.json$|^license.*\.json$)", RegexOptions.IgnoreCase);
        private static readonly Regex Media = new Regex(@"^\.(jpg|jpeg|png|mp4|avi|mkv|xlsx|csv)$", RegexOptions.IgnoreCase);
        private static readonly Regex Metadata = new Regex(@"^\.(json|txt|ini|yaml|yml|config|xml|settings|log)$", RegexOptions.IgnoreCase);
        private static readonly Regex GeneratedDirectory = new Regex(@"^(bin|obj|node_modules|runtimes|__pycache__|\.pytest_cache|\.cache)$", RegexOptions.IgnoreCase);

        public static void AssertPath(string root, string path)
        {
            root = System.IO.Path.GetFullPath(root).TrimEnd('\\', '/');
            string full = System.IO.Path.GetFullPath(path);
            if (!full.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Cleanup path is outside the workspace.");
            for (string current = full; !String.Equals(current, root, StringComparison.OrdinalIgnoreCase); current = System.IO.Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Cleanup does not follow symbolic links or directory junctions.");
        }

        private sealed class Frame
        {
            public string Path;
            public bool Environment;
            public bool Synthetic;
        }

        private static bool ApplicationDirectory(string path)
        {
            if (Directory.Exists(System.IO.Path.Combine(path, "database")) ||
                Directory.Exists(System.IO.Path.Combine(path, "media")) ||
                File.Exists(System.IO.Path.Combine(path, "settings.json")) ||
                File.Exists(System.IO.Path.Combine(path, "identity-database.db")) ||
                File.Exists(System.IO.Path.Combine(path, "config", "settings.json"))) return true;
            foreach (string executable in Directory.EnumerateFiles(path, "*.exe"))
            {
                try { using (File.Open(executable, FileMode.Open, FileAccess.Read, FileShare.None)) { } }
                catch (IOException) { return true; }
                catch (UnauthorizedAccessException) { return true; }
            }
            return false;
        }

        public static CleanupPlan Scan(string root, string path, string group, bool projectBuild, HashSet<string> tracked, string[] active)
        {
            AssertPath(root, path);
            var result = new CleanupPlan();
            var stack = new Stack<Frame>();
            stack.Push(new Frame { Path = path });
            while (stack.Count != 0)
            {
                Frame frame = stack.Pop();
                // Process information can be hidden by Windows permissions. Keep
                // configured application outputs intact even without that signal.
                if (projectBuild && !frame.Synthetic && ApplicationDirectory(frame.Path))
                {
                    result.SkippedApplicationDirectories++;
                    continue;
                }
                bool environment = frame.Environment || File.Exists(System.IO.Path.Combine(frame.Path, "pyvenv.cfg"));
                result.Directories.Add(frame.Path);
                foreach (FileSystemInfo item in new DirectoryInfo(frame.Path).EnumerateFileSystemInfos())
                {
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0) { result.SkippedLinks++; continue; }
                    if ((item.Attributes & FileAttributes.Directory) != 0)
                    {
                        Guid id;
                        bool synthetic = frame.Synthetic ||
                            (String.Equals(new DirectoryInfo(frame.Path).Name, "test-data", StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(item.Name, "N", out id));
                        if (!synthetic && ProtectedDirectory.IsMatch(item.Name)) continue;
                        stack.Push(new Frame { Path = item.FullName, Environment = environment, Synthetic = synthetic });
                        continue;
                    }
                    if (tracked.Contains(item.FullName) || Names.Contains(item.Name)) continue;
                    bool running = false;
                    foreach (string directory in active)
                        if (item.FullName.StartsWith(directory, StringComparison.OrdinalIgnoreCase)) { running = true; break; }
                    if (running) { result.SkippedActive++; continue; }
                    string relative = item.FullName.Substring(path.Length).TrimStart('\\', '/');
                    string[] parts = relative.Split(new char[] { '\\', '/' });
                    bool generated = projectBuild || environment || frame.Synthetic || Binary.Contains(item.Extension);
                    bool runtime = false;
                    for (int i = 0; i < parts.Length - 1; i++)
                    {
                        generated |= GeneratedDirectory.IsMatch(parts[i]);
                        runtime |= String.Equals(parts[i], "runtimes", StringComparison.OrdinalIgnoreCase);
                    }
                    if (!frame.Synthetic)
                    {
                        if (ProtectedFile.IsMatch(item.Name) || Media.IsMatch(item.Extension)) continue;
                        if (projectBuild && Metadata.IsMatch(item.Extension)) continue;
                        if (String.Equals(item.Extension, ".zip", StringComparison.OrdinalIgnoreCase) && !runtime) continue;
                    }
                    if (generated)
                        result.Files.Add(new CleanupFile { Path = item.FullName, Bytes = ((FileInfo)item).Length, Group = group });
                }
            }
            return result;
        }
    }
}
