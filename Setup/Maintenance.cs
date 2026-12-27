// Compiled with the Windows .NET Framework compiler. Only the installer runs this helper.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal static class Maintenance
{
    const string Name = "Hsh Detection Service";
    const string Manifest = @"Maintenance\files.txt";
    const string Settings = @"Service\config\service-settings.json";
    const string License = @"Service\license\license.hshlic";
    static readonly string[] Data = { "config", "database", "license", "media", "logs" };
    static string root, pending, image;
    static readonly SecurityIdentifier Local = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);

    // Keep diagnostics free of paths, credentials, configuration contents and response bodies.
    static int Main(string[] args)
    {
        if (args.Length < 2) return 20;
        try
        {
            root = Path.GetFullPath(args[1]).TrimEnd('\\');
            if (root.Length < 4 || root.Length > 145 || root[1] != ':' ||
                new DriveInfo(Path.GetPathRoot(root)).DriveType != DriveType.Fixed) return 21;
            CheckPath(root);
            pending = At(@"Maintenance\pending");
            image = "\"" + At(@"Service\HshDetectionService.exe") + "\" --installed-web=true";
            switch (args[0])
            {
#if !TEST
                case "prerequisites": return EnsureServerComponents();
#endif
                case "libraries": return CheckLibraries();
                case "prepare": return Prepare(int.Parse(args[2]));
                case "install": return Install(args.Length > 2 ? args[2] : "");
                case "stop": if (Registered()) Stop(); break;
                case "rollback": Rollback(); break;
                case "commit": Commit(); break;
                case "remove": Remove(); break;
                case "probe": return Probe(int.Parse(args[2]));
#if TEST
                case "stage-test": InitializeData(int.Parse(args[2]), "", false); break;
#endif
                default: return 20;
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Maintenance: {0} ({1:X8})", ex.GetType().Name, ex.HResult);
            return 30;
        }
    }

#if !TEST
    // Run in the 64-bit helper so the checks and DISM both see native System32.
    // Inno calls this only on a server with NT version 6.3, before stopping an existing service.
    static int EnsureServerComponents()
    {
        string system = Environment.SystemDirectory;
        Func<bool> mediaInstalled = () => new[] { "mf.dll", "mfplat.dll", "mfreadwrite.dll" }
            .All(name => File.Exists(Path.Combine(system, name)));
        if (!mediaInstalled())
        {
            var start = new ProcessStartInfo(Path.Combine(system, "dism.exe"),
                "/Online /Enable-Feature /FeatureName:ServerMediaFoundation /All /LimitAccess /NoRestart /Quiet");
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.WorkingDirectory = system;
            using (var dism = Process.Start(start))
            {
                dism.WaitForExit();
                if (dism.ExitCode == 3010) return 3010;
                if (dism.ExitCode != 0 || !mediaInstalled()) return 25;
            }
        }
        return File.Exists(Path.Combine(system, "ucrtbase.dll")) ? 0 : 11;
    }
#endif

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);
    [DllImport("kernel32.dll")]
    static extern bool FreeLibrary(IntPtr library);
    [DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint mode);

    static int CheckLibraries()
    {
        // Only search the installed DLL's directory and native System32.
        const uint searchDllLoadDirAndSystem = 0x100 | 0x800;
        SetErrorMode(0x0001 | 0x8000);
        string[] plugins = Directory.GetFiles(At("Service"), "opencv_videoio_ffmpeg*_64.dll");
        if (plugins.Length != 1) return 26;
        foreach (string file in new[] { "hostfxr.dll", "e_sqlite3.dll", "onnxruntime.dll",
                                       "cvextern.dll", Path.GetFileName(plugins[0]) })
        {
            string path = At(@"Service\" + file);
            CheckPath(path);
            IntPtr library = LoadLibraryEx(path, IntPtr.Zero, searchDllLoadDirAndSystem);
            if (library == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                Console.Error.WriteLine("Library check: {0} ({1})", file, error);
                return 26;
            }
            FreeLibrary(library);
        }
        return 0;
    }

    static void CheckPath(string path)
    {
        for (string p = path; p != null; p = Path.GetDirectoryName(p))
            if ((Directory.Exists(p) || File.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException();
    }

    static string At(string relative)
    {
        string path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        return path;
    }

    static void Grant(FileSystemSecurity acl, SecurityIdentifier sid, FileSystemRights rights, bool directory)
    {
        acl.AddAccessRule(new FileSystemAccessRule(sid, rights, directory ?
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None,
            PropagationFlags.None, AccessControlType.Allow));
    }

    static DirectorySecurity RootAcl()
    {
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        Grant(acl, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, true);
        Grant(acl, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, true);
        Grant(acl, Local, FileSystemRights.ReadAndExecute, true);
        return acl;
    }

    static bool Registered()
    {
#if TEST
        // A transaction test must never access the host's service registration.
        return false;
#else
        using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Name))
        {
            if (key == null) return false;
            if (!String.Equals(image, key.GetValue("ImagePath") as string, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException();
            return true;
        }
#endif
    }

    static void Sc(string args)
    {
#if TEST
        throw new InvalidOperationException();
#else
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), args);
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        using (var p = Process.Start(info))
            if (!p.WaitForExit(30000) || p.ExitCode != 0) throw new InvalidOperationException();
#endif
    }

    static bool Stop()
    {
        using (var svc = new ServiceController(Name))
        {
            if (svc.Status == ServiceControllerStatus.Stopped) return false;
            if (svc.Status != ServiceControllerStatus.StopPending) svc.Stop();
            svc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            return true;
        }
    }

    static void Start()
    {
        using (var svc = new ServiceController(Name))
        {
            if (svc.Status == ServiceControllerStatus.Stopped) svc.Start();
            svc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(45));
        }
    }

    static void Remove()
    {
        if (!Registered()) return;
        Stop();
        Sc("delete \"" + Name + "\"");
    }

    public sealed class Binding { public string[] listenUrls { get; set; } }
    public sealed class Config { public Binding http { get; set; } }
    static int ExistingPort(int requested)
    {
        if (!File.Exists(At(Settings))) return requested;
        var cfg = new JavaScriptSerializer().Deserialize<Config>(File.ReadAllText(At(Settings)));
        foreach (var address in cfg.http.listenUrls)
        {
            Uri uri;
            if (Uri.TryCreate(address, UriKind.Absolute, out uri) && uri.Scheme == "http" &&
                (uri.Host == "127.0.0.1" || uri.Host == "localhost")) return uri.Port;
        }
        throw new InvalidDataException();
    }

    static int Prepare(int selected)
    {
        string marker = At(@"Maintenance\installation.txt");
        CheckPath(marker);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any() &&
            (!File.Exists(marker) || !String.Equals(File.ReadAllText(marker), root, StringComparison.OrdinalIgnoreCase)))
            return 21;
        if (Directory.Exists(pending)) return 22;
        bool existing = Registered();
        CheckPath(At(Settings));
        int port = ExistingPort(selected);
        if (port < 1 || port > 65535) return 23;
        foreach (string sub in new[] { @"Web\assets", @"Service\MediaMTX", @"Service\Models", @"Maintenance\previous" })
            CheckPath(At(sub));
#if TEST
        Directory.CreateDirectory(root);
#else
        if (!Directory.Exists(root)) Directory.CreateDirectory(root, RootAcl());
        else Directory.SetAccessControl(root, RootAcl());
#endif
        Directory.CreateDirectory(At("Maintenance"));
        File.WriteAllText(marker, root);
        Directory.CreateDirectory(pending);
        try
        {
            File.WriteAllText(Path.Combine(pending, "port"), port.ToString());
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selected.port"), port.ToString(), Encoding.ASCII);
            if (existing)
            {
                File.WriteAllText(Path.Combine(pending, "existing"), "");
                if (Stop()) File.WriteAllText(Path.Combine(pending, "restart"), "");
            }
            var listener = new TcpListener(IPAddress.Loopback, port);
            try { listener.ExclusiveAddressUse = true; listener.Start(); }
            catch (SocketException) { Rollback(); return 23; }
            finally { listener.Stop(); }

            // The service is stopped. Keep SQLite journals with their databases.
            foreach (string dir in new[] { "config", "database", "license" })
            {
                string source = At(@"Service\" + dir);
                CheckPath(source);
                if (!Directory.Exists(source)) continue;
                foreach (string path in Directory.GetFiles(source))
                {
                    if (dir == "database" && !Path.GetFileName(path).Contains(".db")) continue;
                    CheckPath(path);
                    string copy = Path.Combine(pending, "data", dir, Path.GetFileName(path));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy));
                    File.Copy(path, copy);
                }
            }
            // Move only files from the preceding installer, on this same volume.
            CheckPath(At(Manifest));
            if (File.Exists(At(Manifest)))
            {
                foreach (string rel in File.ReadAllLines(At(Manifest)).Concat(new[] { Manifest }))
                {
                    string path = At(rel);
                    if (Path.IsPathRooted(rel) || rel.Contains("..") ||
                        !(rel.StartsWith(@"Web\") || rel.StartsWith(@"Service\") ||
                          rel == @"Maintenance\Maintenance.exe" || rel == Manifest)) throw new InvalidDataException();
                    if (Data.Any(d => rel.StartsWith(@"Service\" + d + "\\", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException();
                    CheckPath(path);
                    if (!File.Exists(path)) continue;
                    string dest = Path.Combine(pending, "app", rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    File.Move(path, dest);
                }
            }
            return 0;
        }
        catch { Rollback(); throw; }
    }

    static void InitializeData(int port, string license, bool setAcl)
    {
        foreach (string dir in Data)
        {
            string path = At(@"Service\" + dir);
            CheckPath(path);
            Directory.CreateDirectory(path);
            if (setAcl)
            {
                var acl = Directory.GetAccessControl(path);
                Grant(acl, Local, FileSystemRights.Modify, true);
                Directory.SetAccessControl(path, acl);
            }
        }
        foreach (string dir in new[] { @"database\backups", @"media\event-artifacts",
                                       @"media\rejected-plate-artifacts", @"media\parking" })
        {
            CheckPath(At(@"Service\" + dir));
            Directory.CreateDirectory(At(@"Service\" + dir));
        }
        if (File.Exists(At(@"Service\MediaMTX\mediamtx.exe")))
        {
            string yml = At(@"Service\MediaMTX\mediamtx-managed.yml");
            CheckPath(yml);
            if (!File.Exists(yml)) File.WriteAllText(yml, "");
            if (setAcl)
            {
                var acl = File.GetAccessControl(yml);
                Grant(acl, Local, FileSystemRights.Write, false);
                File.SetAccessControl(yml, acl);
            }
        }
        if (!File.Exists(At(Settings)))
        {
            var cfg = new {
                http = new { listenUrls = new[] { BaseUrl(port) }, corsOrigins = new string[0] },
                serviceNodeId = Guid.NewGuid().ToString("N"),
                security = new { apiKey = Guid.NewGuid().ToString("N"), allowLoopbackWithoutApiKey = true }
            };
            File.WriteAllText(At(Settings), new JavaScriptSerializer().Serialize(cfg));
        }
        if (license.Length > 0 && !File.Exists(At(License)))
        {
            if (!String.Equals(Path.GetExtension(license), ".hshlic", StringComparison.OrdinalIgnoreCase) ||
                new FileInfo(license).Length > 1024 * 1024) throw new InvalidDataException();
            File.Copy(license, At(License));
        }
    }

    static string BaseUrl(int port) { return "http://127.0.0.1:" + port; }

    static string Read(int port, string path)
    {
        var request = (HttpWebRequest)WebRequest.Create(BaseUrl(port) + path);
        request.Proxy = null;
        request.Timeout = request.ReadWriteTimeout = 4000;
        request.AllowAutoRedirect = false;
        using (var response = (HttpWebResponse)request.GetResponse())
        using (var reader = new StreamReader(response.GetResponseStream()))
        {
            if (response.StatusCode != HttpStatusCode.OK) throw new InvalidDataException();
            return reader.ReadToEnd();
        }
    }

    public sealed class Activation { public bool isValid { get; set; } }
    public sealed class Status { public bool ready { get; set; } public Activation license { get; set; } }

    static int Probe(int port)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            try
            {
                if (Read(port, "/health/live").Contains("\"live\"") &&
                    Read(port, "/").Contains("id=\"root\""))
                {
                    var status = new JavaScriptSerializer().Deserialize<Status>(Read(port, "/api/v1/service/status"));
                    if (status.license != null && !status.license.isValid) return 10;
                    if (status.ready && Read(port, "/health/ready").Contains("\"ready\"")) return 0;
                }
            }
            catch (WebException) { }
            Thread.Sleep(500);
        } while (timer.Elapsed.TotalSeconds < 45);
        return 24;
    }

    static int Install(string license)
    {
        int port = int.Parse(File.ReadAllText(Path.Combine(pending, "port")));
        File.WriteAllText(Path.Combine(pending, "attempt"), "");
        InitializeData(port, license, true);
        if (!Registered())
        {
            Sc("create \"" + Name + "\" binPath= \"" + image.Replace("\"", "\\\"") +
               "\" start= auto obj= \"NT AUTHORITY\\LocalService\" DisplayName= \"HSH Detection Manager\"");
        }
        Start();
        int result = Probe(port);
        if (result != 0 && result != 10) return result;
        // A successful HTTP response alone is not evidence that SCM still owns
        // the intended installation. Confirm both the image and the running state.
        if (!Registered()) return 27;
        using (var svc = new ServiceController(Name))
            return svc.Status == ServiceControllerStatus.Running ? result : 27;
    }

    // Only the two installer-owned snapshot directories can be purged.
    static void ClearSnapshot(string dir)
    {
        if (!Directory.Exists(dir)) return;
        if (dir != pending && dir != At(@"Maintenance\previous")) throw new IOException();
        ClearChildren(dir);
    }

    static void ClearChildren(string path)
    {
        CheckPath(path);
        foreach (string child in Directory.GetDirectories(path)) ClearChildren(child);
        foreach (string file in Directory.GetFiles(path))
        {
            CheckPath(file);
            File.Delete(file);
        }
        Directory.Delete(path, false);
    }

    static void RestoreFiles(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        CheckPath(from);
        CheckPath(to);
        Directory.CreateDirectory(to);
        foreach (string path in Directory.GetDirectories(from))
            RestoreFiles(path, Path.Combine(to, Path.GetFileName(path)));
        foreach (string path in Directory.GetFiles(from))
        {
            string target = Path.Combine(to, Path.GetFileName(path));
            CheckPath(path);
            CheckPath(target);
            File.Copy(path, target, true);
        }
    }

    static void Rollback()
    {
        if (!Directory.Exists(pending)) return;
        CheckPath(pending);
        bool attempt = File.Exists(Path.Combine(pending, "attempt"));
        if (attempt && Registered())
        {
            if (!File.Exists(Path.Combine(pending, "existing"))) Remove();
            else Stop();
        }
        RestoreFiles(Path.Combine(pending, "app"), root);
        if (attempt)
        {
            string data = Path.Combine(pending, "data");
            string db = Path.Combine(data, "database");
            if (Directory.Exists(db))
                foreach (string file in Directory.GetFiles(db, "*.db"))
                    foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
                    {
                        string sidecar = At(@"Service\database\" + Path.GetFileName(file) + suffix);
                        CheckPath(sidecar);
                        if (!File.Exists(file + suffix)) File.Delete(sidecar);
                    }
            RestoreFiles(data, At("Service"));
        }
        if (File.Exists(Path.Combine(pending, "restart"))) Start();
        ClearSnapshot(pending);
    }

    static void Commit()
    {
        string data = Path.Combine(pending, "data");
        if (Directory.Exists(data))
        {
            string previous = At(@"Maintenance\previous");
            ClearSnapshot(previous);
            CheckPath(data);
            Directory.Move(data, previous);
        }
        ClearSnapshot(pending);
    }
}
