using System;
using System.Globalization;
using System.IO;

namespace Tide
{
    // A restart may miss champion select. Tie the one confirmed hero to this
    // game window and process lifetime, never to the last hero browsed in the UI.
    internal sealed class SessionHero
    {
        private readonly string file, prefix;
        private string saved;

        internal SessionHero(string folder, IntPtr window, int pid, long startTicks)
        {
            if (String.IsNullOrEmpty(folder) || window == IntPtr.Zero || pid <= 0 || startTicks <= 0) return;
            file = Path.Combine(folder, "session-hero.txt");
            prefix = String.Format(CultureInfo.InvariantCulture, "{0} {1} {2} ", window.ToInt64(), pid, startTicks);
        }

        // Older builds appended two space-delimited lists. Drop both even
        // when the old game is no longer running or the overlay is disabled.
        internal static void Migrate(string folder)
        {
            if(String.IsNullOrEmpty(folder))return;
            try {
                var path=Path.Combine(folder,"session-hero.txt");
                var info=new FileInfo(path);
                if(!info.Exists || info.Length>8192)return;
                var parts=File.ReadAllText(path).Split(' ');
                if(parts.Length==6)File.WriteAllText(path,String.Join(" ",parts,0,4));
            } catch(Exception ex) { Program.SmokeLog("Migrate session hero: "+ex.GetType().Name); }
        }

        internal string Read()
        {
            saved = null;
            if (file == null) return null;
            try {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > 8192) return null;
                string line = File.ReadAllText(file);
                if (!line.StartsWith(prefix, StringComparison.Ordinal)) return null;
                string[] fields = line.Substring(prefix.Length).Split(' ');
                int hero;
                if (!Int32.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out hero) || hero <= 0)
                    return null;
                if (fields.Length != 1 && fields.Length != 3) return null;
                saved = line;
                if(fields.Length==3)Save(fields[0]);
                return hero.ToString(CultureInfo.InvariantCulture);
            } catch (Exception ex) { Program.SmokeLog("Read session hero: " + ex.GetType().Name); }
            return null;
        }

        internal void Save(string hero)
        {
            if (file == null) return;
            try {
                if (hero == null) { File.Delete(file); saved = null; return; }
                string line = prefix + hero;
                if (line == saved) return;
                File.WriteAllText(file, line);
                saved = line;
            } catch (Exception ex) { Program.SmokeLog("Save session hero: " + ex.GetType().Name); }
        }
    }
}
