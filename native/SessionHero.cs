using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Tide
{
    // A restart may miss champion select. Tie the one confirmed hero to this
    // game window and process lifetime, never to the last hero browsed in the UI.
    internal sealed class SessionHero
    {
        private readonly string file, prefix;
        private string saved;
        internal string[] Held { get; private set; }
        internal string[] Removed { get; private set; }

        internal SessionHero(string folder, IntPtr window, int pid, long startTicks)
        {
            if (String.IsNullOrEmpty(folder) || window == IntPtr.Zero || pid <= 0 || startTicks <= 0) return;
            file = Path.Combine(folder, "session-hero.txt");
            prefix = String.Format(CultureInfo.InvariantCulture, "{0} {1} {2} ", window.ToInt64(), pid, startTicks);
        }

        internal string Read()
        {
            Held = Removed = new string[0];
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
                // Older caches contain just the champion ID.
                if (fields.Length == 3) {
                    Removed = Ids(fields[2]);
                    Held = Ids(fields[1]).Except(Removed).Take(6).ToArray();
                } else if (fields.Length != 1) return null;
                saved = line;
                return hero.ToString(CultureInfo.InvariantCulture);
            } catch (Exception ex) { Program.SmokeLog("Read session hero: " + ex.GetType().Name); }
            return null;
        }

        private static string[] Ids(string list)
        {
            return list.Split(',').Where(id => id.Length > 0 && id.Length <= 10 &&
                id.All(c => c >= '0' && c <= '9')).Distinct().ToArray();
        }

        internal void Save(string hero, string[] held = null, string[] removed = null)
        {
            if (file == null) return;
            try {
                if (hero == null) { File.Delete(file); saved = null; return; }
                string line = prefix + hero + " " + String.Join(",", held ?? new string[0]) +
                              " " + String.Join(",", removed ?? new string[0]);
                if (line == saved) return;
                File.WriteAllText(file, line);
                saved = line;
            } catch (Exception ex) { Program.SmokeLog("Save session hero: " + ex.GetType().Name); }
        }
    }
}
