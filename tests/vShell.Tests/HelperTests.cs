using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using vShell.Core;
using vShell.Ui;
using Xunit;

namespace vShell.Tests
{
    /// <summary>The plugin helpers of 0.38.267 that have no window: a plugin's own web client, pictures for lists.</summary>
    public class HelperTests
    {
        [Fact]
        public void A_plugins_client_is_kept_until_its_headers_change()
        {
            var headers = new Dictionary<string, string> { { "X-Api-Key", "one" }, { "Accept", "application/json" } };
            HttpClient a = PluginHttp.Client("test-kept", headers, false, 15);
            HttpClient b = PluginHttp.Client("test-kept", new Dictionary<string, string>(headers), false, 15);
            Assert.Same(a, b);
            Assert.Equal("one", a.DefaultRequestHeaders.GetValues("X-Api-Key").Single());
            Assert.Contains("vShell/", string.Join(" ", a.DefaultRequestHeaders.GetValues("User-Agent")));
            Assert.Equal(TimeSpan.FromSeconds(15), a.Timeout);

            headers["X-Api-Key"] = "two";
            HttpClient c = PluginHttp.Client("test-kept", headers, false, 15);
            Assert.NotSame(a, c);
            Assert.Equal("two", c.DefaultRequestHeaders.GetValues("X-Api-Key").Single());
            Assert.NotSame(c, PluginHttp.Client("test-kept", headers, true, 15));       // the certificate setting too
            // another plugin's client is its own, and no headers is fine
            Assert.NotSame(PluginHttp.Client("test-other", null), PluginHttp.Client("test-kept", headers, true, 15));
            Assert.Same(PluginHttp.Client("test-other", null), PluginHttp.Client("test-other", null));
        }

        // a 1 x 1 PNG
        static readonly byte[] Dot = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

        static bool WaitFor(Func<bool> done)
        {
            for (int i = 0; i < 200 && !done(); i++) Thread.Sleep(25);
            return done();
        }

        [Fact]
        public void A_picture_is_fetched_once_and_kept()
        {
            PluginImages.ResetForTests();
            int asked = 0;
            PluginImages.Fetch = delegate (string url)
            {
                Interlocked.Increment(ref asked);
                if (url.Contains("broken")) throw new HttpRequestException("no");
                return Task.FromResult(Dot);
            };
            try
            {
                int before = PluginImages.Version;
                Assert.Null(PluginImages.Get("", 92));
                Assert.Null(PluginImages.Get("https://pictures.test/a.png", 92));          // not here yet
                Assert.True(WaitFor(delegate { return PluginImages.Get("https://pictures.test/a.png", 92) != null; }));
                Assert.True(PluginImages.Version > before);
                Assert.NotNull(PluginImages.Get("https://pictures.test/a.png", 92));
                Assert.Equal(1, asked);

                // one that fails isn't asked for again straight away
                int v = PluginImages.Version;
                Assert.Null(PluginImages.Get("https://pictures.test/broken.png", 92));
                Assert.True(WaitFor(delegate { return PluginImages.Version > v; }));
                Assert.Null(PluginImages.Get("https://pictures.test/broken.png", 92));
                Thread.Sleep(100);
                Assert.Equal(2, asked);
            }
            finally { PluginImages.Fetch = null; PluginImages.ResetForTests(); }
        }
    }
}
