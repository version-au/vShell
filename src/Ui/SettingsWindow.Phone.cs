using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using vShell.Core;

namespace vShell.Ui
{
    /// <summary>Settings > Appearance > Your phone: let a paired phone follow the theme, and the code that pairs it.</summary>
    public sealed partial class SettingsWindow
    {
        static readonly string PhoneGlyph = char.ConvertFromUtf32(0xE8EA);

        string PhoneSummary()
        {
            if (!S.PhoneTheme) return "Off - a paired phone can wear this theme and follow it";
            return NotifyListener.Problem.Length > 0 && !NotifyListener.Listening ? NotifyListener.Problem : "On - a paired phone on this network follows this theme";
        }

        /// <summary>Turning it on makes the key the first time.</summary>
        void SetPhoneTheme(bool v)
        {
            S.PhoneTheme = v;
            if (v && Secret.Unprotect(S.PhoneThemeKey).Length == 0) S.PhoneThemeKey = Secret.Protect(PhoneTheme.NewKey());
        }

        void LookPhone(StackPanel p, Button back)
        {
            PageHeader(p, "Your phone", "Appearance  ›  Your phone", back);
            Header(p, "Follow this theme");
            Check(p, "Let a paired phone follow this theme", delegate { return S.PhoneTheme; }, delegate (bool v)
            {
                SetPhoneTheme(v);
                BuildAppearancePage();
            }, "Only the colours and the widget style are sent, only to a phone you paired, and only on your own network. Windows may ask once " +
               "whether vShell may accept connections - allow it on private networks.");
            if (!S.PhoneTheme) return;

            Header(p, "Pair a phone");
            var box = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
            Button show = null;
            show = Btn("Show the code", delegate
            {
                if (box.Children.Count > 0) { box.Children.Clear(); show.Content = "Show the code"; return; }
                FillPairCode(box);
                show.Content = "Hide the code";
            }, true);
            Place(p, Row("Pairing code", show, false, "Scan it with the launcher on your phone. Anyone who scans it can see this theme, so don't share a picture of it."));
            Place(p, box);
            Place(p, Row("Stop every paired phone", Btn("Make a new code", delegate
            {
                if (Questions.YesNo(this, "Make a new code? Phones you already paired stop following until you pair them again.", "Your phone") != MessageBoxResult.Yes) return;
                S.PhoneThemeKey = Secret.Protect(PhoneTheme.NewKey());
                _mgr.SettingsChanged();
                BuildAppearancePage();
            })));
            LinkRow(p, "", "Port", "On port " + S.NotifyListenPort + ", shared with Notifications › Sent to vShell. After changing it, pair again", null,
                    delegate { OpenNotifyPart("listener"); });
        }

        void FillPairCode(StackPanel box)
        {
            string address = PhoneTheme.Address();
            if (address == null)
            {
                box.Children.Add(Txt("This PC isn't on a network right now. Connect it, then show the code again.", "vsDim", 12.5, false));
                return;
            }
            bool[,] code = QrCode.Make(PhoneTheme.PairText(address, S.NotifyListenPort, Secret.Unprotect(S.PhoneThemeKey), Environment.MachineName));
            // black on white whatever the theme, or a camera may not read it
            int n = code.GetLength(0), size = n + 8;
            var px = new byte[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    px[y * size + x] = y >= 4 && y < n + 4 && x >= 4 && x < n + 4 && code[y - 4, x - 4] ? (byte)0 : (byte)255;
            var img = new Image { Source = BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray8, null, px, size), Width = size * 5, Height = size * 5, HorizontalAlignment = HorizontalAlignment.Left };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            box.Children.Add(img);
            var t = Txt("This PC is " + Environment.MachineName + " at " + address + ". The phone has to be on the same network.", "vsDim", 12.5, false);
            t.TextWrapping = TextWrapping.Wrap;
            t.Margin = new Thickness(0, 8, 0, 0);
            box.Children.Add(t);
        }

        /// <summary>The theme as a phone gets it: colours as #AARRGGBB (the Wallpaper Theme's when that is on) and the widget style.</summary>
        internal static string PhoneThemeJson(BarSettings s)
        {
            WidgetStyle w = s.WidgetStyle ?? new WidgetStyle();
            Theme t = Theme.From(s, 12.5, w.CornerRadius);
            string Hex(Color c) { return "#" + c.A.ToString("X2") + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
            return JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["Background"] = Hex(t.BgColor), ["Background2"] = Hex(t.Bg2Color), ["Gradient"] = t.Gradient, ["GradientAngle"] = t.GradientAngle,
                ["Foreground"] = Hex(t.Fg.Color), ["MainAccent"] = Hex(t.MainAccent.Color), ["SecondaryAccent"] = Hex(t.SecondaryAccent.Color),
                ["CornerRadius"] = w.CornerRadius, ["BorderThickness"] = w.ShowBorder ? w.BorderThickness : 0, ["BorderOpacity"] = w.BorderOpacity,
                ["BorderColor"] = Hex(t.Resolve(w.BorderColor, t.MainAccent).Color), ["Shadow"] = w.ShowShadow, ["GlassEdge"] = w.GlassEdge ?? "Off",
                ["Padding"] = w.Padding, ["Spacing"] = w.Spacing,
            });
        }
    }
}
