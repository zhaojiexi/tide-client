using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;

namespace Tide
{
    internal static class GameScreenshot
    {
        internal static string DirectoryPath
        {
            get
            {
                string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures,
                    Environment.SpecialFolderOption.DoNotVerify);
                if (String.IsNullOrWhiteSpace(pictures))
                    throw new DirectoryNotFoundException("无法确定系统图片文件夹。");
                return Path.Combine(pictures, "潮汐海斗");
            }
        }

        internal static string Save(Bitmap image, string directory)
        {
            return SaveAt(image, directory, DateTime.Now);
        }

        private static string SaveAt(Bitmap image, string directory, DateTime captured)
        {
            if (image == null) throw new ArgumentNullException("image");
            if (String.IsNullOrWhiteSpace(directory)) throw new ArgumentException("截图目录不能为空。", "directory");

            string temporary = null;
            try
            {
                string folder = Directory.CreateDirectory(directory).FullName;
                string file = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
                using (var output = File.Open(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    temporary = file;
                    image.Save(output, ImageFormat.Png);
                }

                // Publish only a complete PNG. File.Move never replaces an existing
                // file, even when two saves finish during the same millisecond.
                string name = "游戏截图_" + captured.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                for (int i = 0; ; ++i)
                {
                    string suffix = i == 0 ? "" : "_" + i.ToString(CultureInfo.InvariantCulture);
                    string path = Path.Combine(folder, name + suffix + ".png");
                    try { File.Move(file, path); }
                    catch (IOException error)
                    {
                        int code = error.HResult & 0xffff;
                        if (code == 80 || code == 183) continue; // ERROR_FILE_EXISTS / ERROR_ALREADY_EXISTS
                        throw;
                    }
                    temporary = null;
                    return path;
                }
            }
            catch (Exception error)
            {
                throw new IOException("截图保存失败（" + directory + "）：" + error.Message, error);
            }
            finally
            {
                if (temporary != null)
                {
                    try { File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
    }
}
