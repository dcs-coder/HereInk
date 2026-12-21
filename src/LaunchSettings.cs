using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace HereInk
{
    internal static partial class FollowSettings
    {
        // The per-user Startup shortcut is the source of truth, including
        // shortcuts made by older versions with the --quiet argument.
        internal static int LaunchMode { get { return LaunchShortcut.Read(Login, Target); } }
        internal static void SetLaunchMode(int value) { LaunchShortcut.Write(Login, Target, value); }
    }

    internal static class LaunchShortcut
    {
        private const string Tray = "--quiet", Wait = "--wait-skydive";
        private const int Foreign = -1;

        private static object Property(object link, string name, params object[] args)
        {
            var flags = args.Length == 0 ? BindingFlags.GetProperty : BindingFlags.SetProperty;
            return link.GetType().InvokeMember(name, flags, null, link, args);
        }

        private static void WithLink(string path, Action<object> action)
        {
            object shell = null, link = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                link = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                    null, shell, new object[] { path });
                action(link);
            }
            finally
            {
                if (link != null) Marshal.ReleaseComObject(link);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        }

        // A missing Startup folder can yield a relative path. Do not inspect
        // or create a same-named shortcut in the caller's working directory.
        private static int Inspect(string path, string target)
        {
            if (!Path.IsPathRooted(path)) throw new IOException("无法定位当前用户的启动文件夹。");
            if (!File.Exists(path)) return 0;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return Foreign;
            int mode = Foreign;
            WithLink(path, delegate(object link) {
                var actual = (string)Property(link, "TargetPath");
                if (!string.Equals(actual, target, StringComparison.OrdinalIgnoreCase)) return;
                string args = ((string)Property(link, "Arguments") ?? "").Trim();
                if (args == Tray) mode = 1;
                else if (args == Wait) mode = 2;
            });
            return mode;
        }

        internal static int Read(string path, string target)
        {
            try { return Math.Max(0, Inspect(path, target)); }
            catch (IOException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
            catch (COMException) { return 0; }
            catch (TargetInvocationException) { return 0; }
        }

        internal static void Write(string path, string target, int mode)
        {
            if (mode < 0 || mode > 2) throw new ArgumentOutOfRangeException("mode");
            int previous = Inspect(path, target);
            if (mode == previous || (mode == 0 && previous == Foreign)) return;
            if (previous == Foreign)
                throw new IOException("同名启动项指向其他程序或使用不同参数，已保留原快捷方式。");
            if (mode == 0) { File.Delete(path); return; }

            // WScript requires a .lnk extension. Create it outside Startup,
            // verify its contents, then atomically publish a same-volume copy.
            string id = Guid.NewGuid().ToString("N");
            string draft = Path.Combine(Path.GetTempPath(), "HereInk-" + id + ".lnk");
            string pending = Path.Combine(Path.GetDirectoryName(path), "HereInk-" + id + ".tmp");
            try
            {
                WithLink(draft, delegate(object link) {
                    Property(link, "TargetPath", target);
                    Property(link, "Arguments", mode == 1 ? Tray : Wait);
                    Property(link, "WorkingDirectory", Path.GetDirectoryName(target));
                    Property(link, "Description", mode == 1 ? "登录时在托盘待命。" : "等候 Skydive 启动后打开圈这里。");
                    link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                });
                if (Inspect(draft, target) != mode)
                    throw new IOException("启动快捷方式校验失败，已保留原设置。");
                File.Copy(draft, pending, false);
                if (previous == 0) File.Move(pending, path);
                else
                {
                    if (Inspect(path, target) != previous)
                        throw new IOException("启动项已被其他程序更改，请重新打开设置。");
                    File.Replace(pending, path, null);
                }
            }
            finally
            {
                if (File.Exists(draft)) File.Delete(draft);
                if (File.Exists(pending)) File.Delete(pending);
            }
        }
    }
}
