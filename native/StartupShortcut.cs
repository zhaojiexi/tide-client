using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Tide
{
    // Read the current user's actual shortcut for Settings. The marker records
    // only that we already offered the default, never the current on/off state.
    internal sealed class StartupShortcut
    {
        private const string Description = "登录 Windows 时启动潮汐海斗（局内版）";
        private const string Arguments = "--autostart";
        private readonly string file;
        private readonly string executable;
        internal StartupShortcut(string folder, string executable)
        {
            if (String.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder))
                throw new DirectoryNotFoundException("无法定位当前用户的启动文件夹。");
            this.executable = Path.GetFullPath(executable);
            file = Path.Combine(folder, "潮汐海斗（局内版）.lnk");
        }

        internal bool Enabled { get { return Target() != null; } }
        internal bool EnableOnce(string marker)
        {
            if (File.Exists(marker)) return false;
            // Claim the first run before making any change. Never restore an item
            // removed by the user in Windows, even after an in-place upgrade.
            using (File.Open(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            if (Enabled) return false;
            SetEnabled(true);
            return true;
        }
        internal bool DifferentCopy { get {
            var target = Target();
            return target != null && !String.Equals(target, executable, StringComparison.OrdinalIgnoreCase);
        } }

        private string Target()
        {
            if (!File.Exists(file)) return null;
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("检测到同名链接，请检查启动文件夹。");
            var link = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)link).Load(file, 0);
                var text = new StringBuilder(32768);
                link.GetDescription(text, text.Capacity);
                bool ours = text.ToString() == Description;
                link.GetArguments(text, text.Capacity);
                if (!ours || text.ToString() != Arguments)
                    throw new InvalidDataException("启动文件夹中已有其他同名快捷方式，已保留。");
                // SLGP_RAWPATH reads the stored path without resolving or launching the target.
                link.GetPath(text, text.Capacity, IntPtr.Zero, 4);
                return text.ToString();
            }
            finally { Marshal.ReleaseComObject(link); }
        }

        internal void SetEnabled(bool enabled)
        {
            string target = Target();
            if (!enabled)
            {
                if (target != null) File.Delete(file);
                return;
            }
            if (String.Equals(target, executable, StringComparison.OrdinalIgnoreCase)) return;
            if (target != null) throw new InvalidOperationException("请先关闭旧位置的开机启动，再重新开启。");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(executable);
                link.SetWorkingDirectory(Path.GetDirectoryName(executable));
                link.SetArguments(Arguments);
                link.SetDescription(Description);
                ((IPersistFile)link).Save(temporary, true);
                File.Move(temporary, file);
            }
            finally
            {
                Marshal.ReleaseComObject(link);
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        [ComImport,Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int size,IntPtr findData,uint flags);
            void GetIDList(out IntPtr id);
            void SetIDList(IntPtr id);
            void GetDescription([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int size);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetWorkingDirectory([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int size);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
            void GetArguments([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder text,int size);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int show);
            void SetShowCmd(int show);
            void GetIconLocation([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int size,out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path,int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path,uint reserved);
            void Resolve(IntPtr window,uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }
    }
}
