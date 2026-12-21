using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using vShell.Core;
using vShell.Ui;
using Xunit;

namespace vShell.Tests
{
    /// <summary>Things that keep what a server says from doing harm: redirects, catalog file names, container names.</summary>
    public class SafetyTests
    {
        /// <summary>A pretend server: answers each address with what the test set, and remembers what it was sent.</summary>
        sealed class Fake : HttpMessageHandler
        {
            public readonly Dictionary<string, Func<HttpResponseMessage>> Answers = new Dictionary<string, Func<HttpResponseMessage>>();
            public readonly List<string> Seen = new List<string>();

            public void Redirect(string from, string to, int code = 302)
            {
                Answers[from] = delegate { var r = new HttpResponseMessage((HttpStatusCode)code); r.Headers.Location = new Uri(to, UriKind.RelativeOrAbsolute); return r; };
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                IEnumerable<string> key;
                string k = request.Headers.TryGetValues("X-Api-Key", out key) ? string.Join(",", key) : "-";
                Seen.Add(request.Method + " " + request.RequestUri + " key=" + k + " auth=" + (request.Headers.Authorization != null ? "yes" : "no") + " body=" + (request.Content != null ? "yes" : "no"));
                Func<HttpResponseMessage> a;
                return Task.FromResult(Answers.TryGetValue(request.RequestUri.ToString(), out a) ? a() : new HttpResponseMessage(HttpStatusCode.OK));
            }
        }

        static HttpClient Client(Fake f)
        {
            var c = new HttpClient(new KeysStayHome(f));
            c.DefaultRequestHeaders.TryAddWithoutValidation("X-Api-Key", "secret");
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "vShell/test");
            return c;
        }

        [Fact]
        public async Task A_redirect_on_the_same_server_keeps_the_key()
        {
            var f = new Fake();
            f.Redirect("http://radarr.example.com:7878/api", "/api/v3");
            HttpResponseMessage r = await Client(f).GetAsync("http://radarr.example.com:7878/api");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal(2, f.Seen.Count);
            Assert.Contains("http://radarr.example.com:7878/api/v3 key=secret", f.Seen[1]);
        }

        [Fact]
        public async Task Plain_http_to_https_on_the_same_host_is_the_same_server()
        {
            var f = new Fake();
            f.Redirect("http://radarr.example.com/api", "https://radarr.example.com/api");
            await Client(f).GetAsync("http://radarr.example.com/api");
            Assert.Contains("https://radarr.example.com/api key=secret", f.Seen[1]);
        }

        [Theory]
        [InlineData("http://elsewhere.example.net/api")]            // another host
        [InlineData("http://radarr.example.com:9999/api")]          // another port: another service
        public async Task A_redirect_elsewhere_goes_without_the_key(string to)
        {
            var f = new Fake();
            f.Redirect("http://radarr.example.com:7878/api", to);
            var req = new HttpRequestMessage(HttpMethod.Get, "http://radarr.example.com:7878/api");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "token");
            HttpResponseMessage r = await Client(f).SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Contains("key=secret auth=yes", f.Seen[0]);
            Assert.Contains(to + " key=- auth=no", f.Seen[1]);
        }

        [Fact]
        public async Task Https_is_never_followed_down_to_plain_http()
        {
            var f = new Fake();
            f.Redirect("https://radarr.example.com/api", "http://radarr.example.com/api");
            HttpResponseMessage r = await Client(f).GetAsync("https://radarr.example.com/api");
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
            Assert.Single(f.Seen);
        }

        [Fact]
        public async Task A_post_becomes_a_get_on_302_and_keeps_its_body_on_307_only_on_the_same_server()
        {
            var f = new Fake();
            f.Redirect("http://a.example.com/one", "/two");
            await Client(f).PostAsync("http://a.example.com/one", new StringContent("x"));
            Assert.StartsWith("GET http://a.example.com/two", f.Seen[1]);
            Assert.Contains("body=no", f.Seen[1]);

            f = new Fake();
            f.Redirect("http://a.example.com/one", "/two", 307);
            await Client(f).PostAsync("http://a.example.com/one", new StringContent("x"));
            Assert.StartsWith("POST http://a.example.com/two", f.Seen[1]);
            Assert.Contains("body=yes", f.Seen[1]);

            f = new Fake();
            f.Redirect("http://a.example.com/one", "http://b.example.com/two", 307);
            HttpResponseMessage r = await Client(f).PostAsync("http://a.example.com/one", new StringContent("x"));
            Assert.Equal(307, (int)r.StatusCode);
            Assert.Single(f.Seen);
        }

        [Fact]
        public async Task Redirects_in_a_circle_stop()
        {
            var f = new Fake();
            f.Redirect("http://a.example.com/one", "/two");
            f.Redirect("http://a.example.com/two", "/one");
            HttpResponseMessage r = await Client(f).GetAsync("http://a.example.com/one");
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
            Assert.Equal(9, f.Seen.Count);
        }

        [Theory]
        [InlineData("vShell.Komodo", true)]
        [InlineData("My Plugin_2-beta", true)]
        [InlineData("..\\..\\Startup\\evil", false)]
        [InlineData("../evil", false)]
        [InlineData("C:\\evil", false)]
        [InlineData(".hidden", false)]
        [InlineData("a..b", false)]
        [InlineData("", false)]
        public void Catalog_file_names_cant_point_outside_the_plugins_folder(string name, bool ok)
        {
            Assert.Equal(ok, PluginStore.SafeFileName(name));
        }

        [Theory]
        [InlineData("radarr", "docker exec -it radarr sh -c")]
        [InlineData("arr_stack-radarr.1", "docker exec -it arr_stack-radarr.1 sh -c")]
        [InlineData("x; rm -rf /", "docker exec -it xrm-rf sh -c")]
        [InlineData("$(reboot)", "docker exec -it reboot sh -c")]
        [InlineData("a`b|c&d", "docker exec -it abcd sh -c")]
        [InlineData("--privileged", "docker exec -it privileged sh -c")]
        public void A_container_name_cant_add_commands_to_the_shell_line(string name, string starts)
        {
            Assert.StartsWith(starts, TermOpen.DockerShell(name));
        }

        [Fact]
        public void A_container_name_with_nothing_usable_runs_nothing()
        {
            Assert.DoesNotContain("docker", TermOpen.DockerShell("$;|"));
            Assert.DoesNotContain("docker", TermOpen.DockerShell(null));
        }
    }
}
