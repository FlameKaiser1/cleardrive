using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ClearDrive
{
    public class MainForm : Form
    {
        private readonly WebView2 _webView;
        private readonly ClearDriveEngine _engine;
        private readonly JavaScriptSerializer _json;
        private readonly string _appDir;
        private readonly NotifyIcon _trayIcon;
        private readonly Timer _lowSpaceTimer;
        private bool _warnedLowSpace = false;

        public MainForm()
        {
            _appDir = AppDomain.CurrentDomain.BaseDirectory;
            _engine = new ClearDriveEngine(_appDir);
            _engine.OnProgressEvent = delegate(string json) { SendJson(json); };
            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = 32 * 1024 * 1024;

            this.Text = "CLEARDRIVE — Tactile Windows C: Drive & Duplicate Rescuer";
            this.BackColor = Color.FromArgb(216, 214, 207); // Brushed warm aluminum chassis
            this.StartPosition = FormStartPosition.CenterScreen;
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            this.ClientSize = new Size(Math.Min(1280, Math.Max(420, work.Width - 48)), Math.Min(840, Math.Max(560, work.Height - 48)));
            this.MinimumSize = new Size(380, 560);
            this.WindowState = FormWindowState.Maximized;

            try
            {
                Icon ic = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ic != null) this.Icon = ic;
            }
            catch { }

            _webView = new WebView2();
            _webView.Dock = DockStyle.Fill;
            _webView.DefaultBackgroundColor = Color.FromArgb(216, 214, 207);
            this.Controls.Add(_webView);

            // Windows System Tray Monitor + Low C: Space Alert
            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = this.Icon ?? SystemIcons.Application;
            _trayIcon.Visible = true;
            UpdateTrayTooltip();
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Open CLEARDRIVE", null, delegate { RestoreFromTray(); });
            menu.Items.Add("Quick Safe C: Clean", null, delegate
            {
                Task.Run(delegate
                {
                    _engine.CleanWindowsBloat(new List<string> { "temp_files", "browser_cache", "gpu_installers", "wer_logs" });
                    this.BeginInvoke((Action)delegate { UpdateTrayTooltip(); });
                });
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit CLEARDRIVE", null, delegate { Application.Exit(); });
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.DoubleClick += delegate { RestoreFromTray(); };

            _lowSpaceTimer = new Timer();
            _lowSpaceTimer.Interval = 900000; // 15 minutes
            _lowSpaceTimer.Tick += delegate { CheckLowCSpaceAlert(); };
            _lowSpaceTimer.Start();

            this.Load += async delegate { await InitWebViewAsync(); };
            this.FormClosed += delegate { try { _trayIcon.Visible = false; _trayIcon.Dispose(); } catch { } };
        }

        private void UpdateTrayTooltip()
        {
            try
            {
                double free = _engine.GetCFreeGb();
                string txt = free >= 0 ? ("CLEARDRIVE — C: " + free + " GB Free") : "CLEARDRIVE";
                _trayIcon.Text = txt.Length > 63 ? txt.Substring(0, 63) : txt;
            }
            catch { }
        }

        private void CheckLowCSpaceAlert()
        {
            UpdateTrayTooltip();
            try
            {
                double free = _engine.GetCFreeGb();
                int limit = _engine.GetAutoGuardThresholdGb();
                if (free >= 0 && free < limit && !_warnedLowSpace)
                {
                    _warnedLowSpace = true;
                    _trayIcon.ShowBalloonTip(5000, "CLEARDRIVE: C: Drive Getting Low", "Only " + free + " GB free on C: drive. Click the tray icon to run a safe clean.", ToolTipIcon.Warning);
                }
                else if (free >= limit + 5)
                {
                    _warnedLowSpace = false;
                }
            }
            catch { }
        }

        private void MinimizeToTray()
        {
            UpdateTrayTooltip();
            this.Hide();
            try { _trayIcon.ShowBalloonTip(2500, "CLEARDRIVE in System Tray", _trayIcon.Text + " · Double-click to open anytime.", ToolTipIcon.Info); }
            catch { }
        }

        private void RestoreFromTray()
        {
            this.Show();
            if (this.WindowState == FormWindowState.Minimized) this.WindowState = FormWindowState.Normal;
            this.Activate();
        }

        private async Task InitWebViewAsync()
        {
            try
            {
                // Keep WebView2 cache strictly inside the app folder on D: drive (uses 0 MB on C: drive!)
                string userData = Path.Combine(_appDir, @"cache\WebView2");
                if (!Directory.Exists(userData)) Directory.CreateDirectory(userData);
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, userData);
                await _webView.EnsureCoreWebView2Async(env);

                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
                _webView.CoreWebView2.Settings.IsZoomControlEnabled = false;

                string uiDir = Path.Combine(_appDir, "ui");
                _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "cleardrive.app",
                    uiDir,
                    CoreWebView2HostResourceAccessKind.Allow
                );
                _webView.CoreWebView2.WebMessageReceived += OnWebMessage;
                _webView.CoreWebView2.Navigate("https://cleardrive.app/index.html");
            }
            catch (Exception ex)
            {
                MessageBox.Show("CLEARDRIVE requires Microsoft Edge WebView2 Runtime.\n\n" + ex.Message, "CLEARDRIVE", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string raw;
            try { raw = e.WebMessageAsJson; }
            catch { return; }

            Task.Run(delegate
            {
                try
                {
                    Dictionary<string, object> req = _json.Deserialize<Dictionary<string, object>>(raw);
                    if (req == null) return;
                    string id = req.ContainsKey("id") && req["id"] != null ? req["id"].ToString() : "";
                    string action = req.ContainsKey("action") && req["action"] != null ? req["action"].ToString() : "";
                    Dictionary<string, object> payload = req.ContainsKey("payload") ? req["payload"] as Dictionary<string, object> : null;

                    if (action == "restart_admin")
                    {
                        this.BeginInvoke((Action)RestartAsAdmin);
                        return;
                    }

                    if (action == "minimize_tray")
                    {
                        this.BeginInvoke((Action)MinimizeToTray);
                        return;
                    }

                    if (action == "pick_folder")
                    {
                        this.BeginInvoke((Action)delegate
                        {
                            string picked = BrowseFolder();
                            string resp = "{\"id\":" + _json.Serialize(id) + ",\"data\":{\"ok\":" + (string.IsNullOrEmpty(picked) ? "false" : "true") + ",\"path\":" + _json.Serialize(picked ?? "") + "}}";
                            SendJson(resp);
                        });
                        return;
                    }

                    if (action == "auto_guard_save" || action == "create_shortcut")
                    {
                        if (payload == null) payload = new Dictionary<string, object>();
                        payload["_exe_path"] = Application.ExecutablePath;
                    }

                    string dataJson = _engine.Dispatch(action, payload);
                    SendJson("{\"id\":" + _json.Serialize(id) + ",\"data\":" + dataJson + "}");
                }
                catch { }
            });
        }

        private void SendJson(string json)
        {
            try
            {
                if (this.IsDisposed || !this.IsHandleCreated) return;
                this.BeginInvoke((Action)delegate
                {
                    try
                    {
                        if (!this.IsDisposed && _webView != null && _webView.CoreWebView2 != null)
                            _webView.CoreWebView2.PostWebMessageAsJson(json);
                    }
                    catch { }
                });
            }
            catch { }
        }

        private string BrowseFolder()
        {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog())
            {
                fbd.Description = "Pick a personal folder to scan with Czkawka Rust Engine (System folders are protected)";
                fbd.ShowNewFolderButton = false;
                if (fbd.ShowDialog(this) == DialogResult.OK) return fbd.SelectedPath;
            }
            return "";
        }

        private void RestartAsAdmin()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath);
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
                Application.Exit();
            }
            catch { }
        }
    }

    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main(string[] args)
        {
            if (args != null)
            {
                foreach (string a in args)
                {
                    if (string.Equals(a, "--auto-clean", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            ClearDriveEngine bg = new ClearDriveEngine(AppDomain.CurrentDomain.BaseDirectory);
                            bg.RunSilentAutoGuard();
                        }
                        catch { }
                        return;
                    }
                }
            }
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
