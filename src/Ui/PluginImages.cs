using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using vShell.Core;

namespace vShell.Ui
{
    /// <summary>
    /// Pictures from the internet for plugins' lists (posters, covers): each is downloaded once, made small and kept for the session -
    /// one store for every plugin, so the same poster asked for by three of them is fetched and held once.
    /// </summary>
    [PluginApi]
    public static class PluginImages
    {
        const int Most = 1200;
        static readonly Dictionary<string, ImageSource> Cache = new Dictionary<string, ImageSource>();
        static readonly HashSet<string> Loading = new HashSet<string>();
        static readonly Dictionary<string, DateTime> Failed = new Dictionary<string, DateTime>();     // when each failed: asked for again after a few minutes
        static int _version;

        /// <summary>For tests: what fetches a picture's bytes (null = the internet).</summary>
        internal static Func<string, Task<byte[]>> Fetch;

        /// <summary>Goes up whenever a picture arrives (or fails): put it in a list's signature, so the list is drawn again.</summary>
        public static int Version { get { return Volatile.Read(ref _version); } }

        /// <summary>
        /// The picture, or null for now - it is fetched in the background and Version goes up when it is here. decodeWidth = how wide
        /// it is kept, in pixels (about twice the width it is shown at). One that fails is asked for again after 5 minutes.
        /// </summary>
        public static ImageSource Get(string url, int decodeWidth)
        {
            if (string.IsNullOrEmpty(url)) return null;
            if (decodeWidth < 1) decodeWidth = 1;
            string key = decodeWidth + "|" + url;
            lock (Cache)
            {
                ImageSource img;
                if (Cache.TryGetValue(key, out img)) return img;
                DateTime failed;
                if (Failed.TryGetValue(key, out failed) && DateTime.UtcNow - failed < TimeSpan.FromMinutes(5)) return null;
                if (!Loading.Add(key)) return null;
                if (Cache.Count > Most) Cache.Clear();
                if (Failed.Count > Most) Failed.Clear();
            }
            Task.Run(async delegate
            {
                try
                {
                    byte[] data = Fetch != null
                        ? await Fetch(url).ConfigureAwait(false)
                        : await PluginHttp.Client("posters").GetByteArrayAsync(url).ConfigureAwait(false);
                    var bmp = new BitmapImage();
                    using (var ms = new MemoryStream(data))
                    {
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.DecodePixelWidth = decodeWidth;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                    }
                    bmp.Freeze();
                    lock (Cache) { Cache[key] = bmp; Loading.Remove(key); Failed.Remove(key); }
                }
                catch
                {
                    lock (Cache) { Failed[key] = DateTime.UtcNow; Loading.Remove(key); }
                }
                Interlocked.Increment(ref _version);
            });
            return null;
        }

        internal static void ResetForTests()
        {
            lock (Cache) { Cache.Clear(); Loading.Clear(); Failed.Clear(); }
        }
    }
}
