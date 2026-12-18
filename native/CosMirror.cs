using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Tide
{
    // Only the release build can choose a COS host. Never read the update
    // endpoint from page input, a mutable cache or a saved statistics source.
    internal static class CosMirror
    {
        internal static readonly string Root = ReadRoot();

        internal static string Parse(string host)
        {
            host = (host ?? "").Trim();
            if (host.Length > 128 || !Regex.IsMatch(host,
                @"\A[a-z0-9][a-z0-9-]{0,49}-[0-9]{5,15}\.cos\.[a-z]{2}-[a-z0-9-]{2,32}\.myqcloud\.com\z"))
                return "";
            return "https://" + host + "/tide/";
        }

        private static string ReadRoot()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("cos-domain.txt"))
            {
                if (stream == null || stream.Length > 256) return "";
                using (var reader = new StreamReader(stream)) return Parse(reader.ReadToEnd());
            }
        }
    }
}
