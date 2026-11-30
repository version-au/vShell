using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace VMediarr
{
    /// <summary>One download in vMediarr's queue (/api/v1/overview).</summary>
    public sealed class VmDownload
    {
        public int Id;
        public string Title = "", Release = "", State = "", TimeLeft = "", Message = "", Link = "", Kind = "", Episodes = "", Poster = "", Quality = "";
        public double Progress;
        public long Size;
        public bool Problem { get { return State == "failed" || State == "importFailed"; } }
        public bool IsSeries { get { return Kind == "series"; } }
    }

    /// <summary>An episode coming in the next week.</summary>
    public sealed class VmComing
    {
        public string Title = "", Episode = "", Name = "", Link = "", Poster = "";
        public bool HasFile;
        public DateTime AtUtc;
    }

    /// <summary>A request waiting for approval (vMediarr 0.0.39).</summary>
    public sealed class VmRequest
    {
        public int Id, TmdbId, Year;
        public string Kind = "", Title = "", Poster = "", By = "", Seasons = "", Link = "";
        public bool Is4k;
        public DateTime AtUtc;
        public bool IsSeries { get { return Kind == "series"; } }
    }

    /// <summary>A file added lately (vMediarr 0.0.39).</summary>
    public sealed class VmRecent
    {
        public string Kind = "", Title = "", Sub = "", Poster = "", Link = "";
        public DateTime AtUtc;
        public bool IsSeries { get { return Kind == "series"; } }
    }

    /// <summary>A title from TMDB's trending / upcoming lists, with where it stands in vMediarr (/api/v1/discover).</summary>
    public sealed class VmTitle
    {
        public int TmdbId, Year;
        public string Kind = "", Title = "", Date = "", Poster = "", Overview = "", Link = "";
        /// <summary>"here" (downloaded), "library" (in vMediarr, not all there yet), "asked" (waiting for approval) or "" (not in vMediarr).</summary>
        public string Status = "";
        public bool IsSeries { get { return Kind == "series"; } }

        public static List<VmTitle> ParseList(string json)
        {
            var list = new List<VmTitle>();
            using (var d = JsonDocument.Parse(json))
                foreach (var e in d.RootElement.GetProperty("items").EnumerateArray())
                    list.Add(new VmTitle
                    {
                        TmdbId = J.Int(e, "tmdbId"), Year = J.Int(e, "year"), Kind = J.Str(e, "kind"), Title = J.Str(e, "title"), Date = J.Str(e, "date"),
                        Poster = J.Str(e, "poster"), Overview = J.Str(e, "overview"), Link = J.Str(e, "link"), Status = J.Str(e, "status"),
                    });
            return list;
        }
    }

    /// <summary>A season of a series, to pick what to add (/api/v1/seasons/{tmdbId}).</summary>
    public sealed class VmSeason
    {
        public int Number, Episodes;
        public string Name = "";
        /// <summary>"library", "asked" or "".</summary>
        public string Status = "";

        public static List<VmSeason> ParseList(string json)
        {
            var list = new List<VmSeason>();
            using (var d = JsonDocument.Parse(json))
                foreach (var e in d.RootElement.GetProperty("seasons").EnumerateArray())
                    list.Add(new VmSeason { Number = J.Int(e, "number"), Episodes = J.Int(e, "episodes"), Name = J.Str(e, "name"), Status = J.Str(e, "status") });
            return list;
        }
    }

    /// <summary>What vMediarr said last (swapped whole on the UI thread, never changed).</summary>
    public sealed class VmSnapshot
    {
        public bool Ok, Checked;
        public string Error = "", Version = "";
        public int Movies, Series, Downloading, Problems, RequestsWaiting;
        public long LastEvent;
        public List<VmDownload> Queue = new List<VmDownload>();
        public List<VmComing> ComingUp = new List<VmComing>();
        public List<VmRequest> Requests = new List<VmRequest>();
        public List<VmRecent> Recent = new List<VmRecent>();
        /// <summary>The server sends requests / recent / posters (vMediarr 0.0.39 and newer).</summary>
        public bool Full;
        public DateTime AtUtc = DateTime.UtcNow;

        public static VmSnapshot Parse(string json)
        {
            var s = new VmSnapshot { Ok = true, Checked = true };
            using (var d = JsonDocument.Parse(json))
            {
                var r = d.RootElement;
                s.Version = J.Str(r, "version");
                s.Movies = J.Int(r, "movies");
                s.Series = J.Int(r, "series");
                s.Downloading = J.Int(r, "downloading");
                s.Problems = J.Int(r, "problems");
                s.RequestsWaiting = J.Int(r, "requestsWaiting");
                s.LastEvent = r.TryGetProperty("lastEvent", out var le) && le.ValueKind == JsonValueKind.Number ? le.GetInt64() : 0;
                if (r.TryGetProperty("queue", out var q))
                    foreach (var g in q.EnumerateArray())
                        s.Queue.Add(new VmDownload
                        {
                            Id = J.Int(g, "id"), Title = J.Str(g, "title"), Release = J.Str(g, "release"), State = J.Str(g, "state"), TimeLeft = J.Str(g, "timeLeft"), Message = J.Str(g, "message"),
                            Link = J.Str(g, "link"), Kind = J.Str(g, "kind"), Episodes = J.Str(g, "episodes"), Poster = J.Str(g, "poster"), Quality = J.Str(g, "quality"),
                            Progress = J.Num(g, "progress"), Size = (long)J.Num(g, "size"),
                        });
                if (r.TryGetProperty("comingUp", out var c))
                    foreach (var e in c.EnumerateArray())
                        s.ComingUp.Add(new VmComing
                        {
                            Title = J.Str(e, "title"), Episode = J.Str(e, "episode"), Name = J.Str(e, "name"), Link = J.Str(e, "link"), Poster = J.Str(e, "poster"),
                            HasFile = e.TryGetProperty("hasFile", out var hf) && hf.ValueKind == JsonValueKind.True, AtUtc = J.Date(e, "at"),
                        });
                if (r.TryGetProperty("requests", out var rq) && rq.ValueKind == JsonValueKind.Array)
                {
                    s.Full = true;
                    foreach (var e in rq.EnumerateArray())
                        s.Requests.Add(new VmRequest
                        {
                            Id = J.Int(e, "id"), TmdbId = J.Int(e, "tmdbId"), Year = J.Int(e, "year"), Kind = J.Str(e, "kind"), Title = J.Str(e, "title"), Poster = J.Str(e, "poster"),
                            By = J.Str(e, "by"), Seasons = J.Str(e, "seasons"), Link = J.Str(e, "link"), AtUtc = J.Date(e, "at"),
                            Is4k = e.TryGetProperty("is4k", out var k) && k.ValueKind == JsonValueKind.True,
                        });
                }
                if (r.TryGetProperty("recent", out var rc) && rc.ValueKind == JsonValueKind.Array)
                    foreach (var e in rc.EnumerateArray())
                        s.Recent.Add(new VmRecent { Kind = J.Str(e, "kind"), Title = J.Str(e, "title"), Sub = J.Str(e, "sub"), Poster = J.Str(e, "poster"), Link = J.Str(e, "link"), AtUtc = J.Date(e, "at") });
            }
            return s;
        }
    }

    /// <summary>Something vMediarr says happened (/api/v1/events).</summary>
    public sealed class VmEvent
    {
        public long Id;
        public string Kind = "", Title = "", Detail = "", Look = "", Link = "";
        public bool ToVShell;

        public static List<VmEvent> ParseList(string json)
        {
            var list = new List<VmEvent>();
            using (var d = JsonDocument.Parse(json))
                foreach (var e in d.RootElement.GetProperty("events").EnumerateArray())
                    list.Add(new VmEvent
                    {
                        Id = e.GetProperty("id").GetInt64(), Kind = J.Str(e, "kind"), Title = J.Str(e, "title"), Detail = J.Str(e, "detail"), Look = J.Str(e, "look"), Link = J.Str(e, "link"),
                        ToVShell = !e.TryGetProperty("toVShell", out var tv) || tv.ValueKind != JsonValueKind.False,
                    });
            return list;
        }
    }

    /// <summary>Reading vMediarr's JSON (anything missing or of another type = empty / 0).</summary>
    static class J
    {
        public static string Str(JsonElement e, string n) { return e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : ""; }
        public static int Int(JsonElement e, string n) { return e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : 0; }
        public static double Num(JsonElement e, string n) { return e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0; }
        public static DateTime Date(JsonElement e, string n)
        {
            return e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && DateTime.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : DateTime.MinValue;
        }
    }
}
