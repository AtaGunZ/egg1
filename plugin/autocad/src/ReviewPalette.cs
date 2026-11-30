using System;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Autodesk.AutoCAD.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace BimCheck.AutoCad
{
    /// <summary>The docked BIMCheck panel: the engine's review UI inside AutoCAD, next to the drawing.</summary>
    internal static class ReviewPalette
    {
        private static PaletteSet? _set;
        private static ReviewControl? _control;

        public static ReviewControl Show()
        {
            if (_set == null)
            {
                _control = new ReviewControl();
                _set = new PaletteSet("BIMCheck", new Guid("6d8f6c2e-4f0a-4b3a-9d58-2b7c1d3e9a41"))
                {
                    Style = PaletteSetStyles.ShowPropertiesMenu | PaletteSetStyles.ShowAutoHideButton | PaletteSetStyles.ShowCloseButton,
                    MinimumSize = new System.Drawing.Size(360, 400),
                    Size = new System.Drawing.Size(460, 700),
                    DockEnabled = DockSides.Left | DockSides.Right,
                };
                _set.Add("Check", _control);
                _set.Dock = DockSides.Right;
            }
            _set.Visible = true;
            return _control!;
        }

        public static bool IsOpen => _set != null && _set.Visible;
        public static ReviewControl? Control => _control;
    }

    internal sealed class ReviewControl : UserControl
    {
        private readonly WebView2 _web = new WebView2 { Dock = DockStyle.Fill };
        private string? _pending;
        private bool _ready;

        public ReviewControl()
        {
            Controls.Add(_web);
            _ = InitAsync();
        }

        private async System.Threading.Tasks.Task InitAsync()
        {
            try
            {
                // AutoCAD's own folder is not writable and shared: keep the browser profile in our data folder.
                var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BimCheck", "WebView2");
                var env = await CoreWebView2Environment.CreateAsync(null, profile);
                await _web.EnsureCoreWebView2Async(env);
                _web.CoreWebView2.Settings.AreDevToolsEnabled = true;
                _web.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _web.CoreWebView2.WebMessageReceived += OnMessage;
                _ready = true;
                if (_pending != null) { var p = _pending; _pending = null; Apply(p); }
                else ShowStatus("BIMCheck", "Ready. Run BIMCHECK to check the open drawing.");
            }
            catch (Exception ex)
            {
                Controls.Clear();
                Controls.Add(new Label
                {
                    Dock = DockStyle.Fill, Padding = new Padding(16),
                    Text = "The BIMCheck panel needs the Microsoft Edge WebView2 Runtime.\r\nInstall it from https://go.microsoft.com/fwlink/p/?LinkId=2124703 and restart AutoCAD.\r\n\r\n" + ex.Message
                });
            }
        }

        /// <summary>Show a short message (starting the engine, errors) while the real UI is not available.</summary>
        public void ShowStatus(string title, string message, bool error = false)
        {
            var color = error ? "#b3261e" : "#444";
            var html = "<html><body style=\"font:14px Segoe UI,sans-serif;margin:24px;color:" + color + "\"><h3 style=\"margin:0 0 8px\">" +
                       WebUtility.HtmlEncode(title) + "</h3><div style=\"white-space:pre-wrap\">" + WebUtility.HtmlEncode(message) + "</div></body></html>";
            CurrentUrl = null;
            Apply("html:" + html);
        }

        /// <summary>The engine URL currently shown, or null while a status message is shown.</summary>
        public string? CurrentUrl { get; private set; }

        public void Navigate(string url)
        {
            if (CurrentUrl == url) return;   // already showing this project: it updates itself live
            CurrentUrl = url;
            Apply("url:" + url);
        }

        private void Apply(string what)
        {
            if (!_ready) { _pending = what; return; }
            if (what.StartsWith("url:")) _web.CoreWebView2.Navigate(what.Substring(4));
            else _web.NavigateToString(what.Substring(5));
        }

        /// <summary>Messages from the review UI: <c>{"type":"zoom","handles":["1A2","1A3"]}</c>.</summary>
        private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                var root = doc.RootElement;
                if (root.TryGetProperty("type", out var t) && t.GetString() == "zoom" && root.TryGetProperty("handles", out var hs))
                {
                    var list = new System.Collections.Generic.List<string>();
                    foreach (var h in hs.EnumerateArray()) { var s = h.GetString(); if (!string.IsNullOrEmpty(s)) list.Add(s!); }
                    Zoomer.ZoomTo(AcApp.DocumentManager.MdiActiveDocument, list);
                }
            }
            catch { /* a malformed message from the page must not disturb AutoCAD */ }
        }
    }
}
