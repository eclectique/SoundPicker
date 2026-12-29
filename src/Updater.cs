using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace SoundPicker
{
    class UpdateInfo
    {
        public Version Version;
        public string Notes, AssetUrl, Sha256;
        public long Size;

        public string VersionText { get { return Version.Major + "." + Version.Minor + "." + Version.Build; } }
        public bool IsNewer { get { return Version > new Version(Program.Version); } }
    }

    // New versions come from the project's releases on GitHub. Nothing is installed without the user's click, and only a file
    // that passes every check in Download.
    static class Updater
    {
        const string Repository = "eclectique/SoundPicker";
        const long LargestDownload = 50 * 1024 * 1024;
        public const string Page = "https://github.com/" + Repository + "/releases/latest";
        static string latestUrl = "https://api.github.com/repos/" + Repository + "/releases/latest";
        static string downloadPrefix = "https://github.com/" + Repository + "/releases/download/";

        static HttpWebRequest Request(string url)
        {
            // TLS 1.2; .NET 4 programs don't ask for it by themselves
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "SoundPicker/" + Program.Version;
            request.Timeout = request.ReadWriteTimeout = 20000;
            return request;
        }

        // The latest release
        public static UpdateInfo Latest()
        {
            var request = Request(latestUrl);
            request.Accept = "application/vnd.github+json";
            string json;
            try
            {
                using (var response = request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8)) json = reader.ReadToEnd();
            }
            catch (WebException ex)
            {
                var response = ex.Response as HttpWebResponse;
                if (response != null && response.StatusCode == HttpStatusCode.NotFound) throw new InvalidOperationException("There is no release on GitHub.");
                throw;
            }
            return Parse(json);
        }

        static UpdateInfo Parse(string json)
        {
            var release = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(json);
            Version version;
            string tag = Text(release, "tag_name").TrimStart('v', 'V');
            if (!Version.TryParse(tag, out version) || version.Build < 0) throw new InvalidDataException("The latest release has no version number (" + tag + ").");
            var info = new UpdateInfo { Version = new Version(version.Major, version.Minor, version.Build), Notes = Text(release, "body") };
            object list;
            release.TryGetValue("assets", out list);
            foreach (var asset in ((System.Collections.IEnumerable)list ?? new object[0]).OfType<Dictionary<string, object>>())
            {
                if (Text(asset, "name") != "SoundPicker-" + info.VersionText + "-win.zip") continue;
                info.AssetUrl = Text(asset, "browser_download_url");
                string digest = Text(asset, "digest");
                if (digest.StartsWith("sha256:")) info.Sha256 = digest.Substring(7);
                info.Size = Convert.ToInt64(asset["size"]);
            }
            return info;
        }

        static string Text(Dictionary<string, object> values, string key)
        {
            object value;
            return values.TryGetValue(key, out value) && value != null ? value.ToString() : "";
        }

        static string NewFolder()
        {
            string folder = Path.Combine(Path.GetTempPath(), "SoundPicker-update-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(folder);
            return folder;
        }

        // Downloads and checks the new version; returns the program file. It has to come from the project's own releases, have
        // the size and the SHA-256 that GitHub gives for it, and contain a SoundPicker.exe of just that version.
        public static string Download(UpdateInfo info, Action<int> progress)
        {
            if (string.IsNullOrEmpty(info.AssetUrl)) throw new InvalidDataException("The release has no download for Windows.");
            if (!info.AssetUrl.StartsWith(downloadPrefix, StringComparison.Ordinal)) throw new InvalidDataException("The download isn't from SoundPicker's own page.");
            if (string.IsNullOrEmpty(info.Sha256)) throw new InvalidDataException("GitHub gives no checksum for the download, so it can't be checked.");
            if (info.Size <= 0 || info.Size > LargestDownload) throw new InvalidDataException("The download has an unexpected size.");
            string folder = NewFolder(), zip = Path.Combine(folder, "update.zip"), exe = Path.Combine(folder, "SoundPicker.exe");
            try
            {
                using (var response = Request(info.AssetUrl).GetResponse())
                using (var source = response.GetResponseStream())
                using (var file = new FileStream(zip, FileMode.CreateNew, FileAccess.ReadWrite))
                {
                    var buffer = new byte[65536];
                    long total = 0;
                    int read;
                    while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        total += read;
                        if (total > info.Size) break;
                        file.Write(buffer, 0, read);
                        progress((int)(total * 100 / info.Size));
                    }
                    if (total != info.Size) throw new InvalidDataException("The download is incomplete. Try again later.");
                    file.Position = 0;
                    using (var sha = SHA256.Create())
                        if (!string.Equals(BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""), info.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("The download is damaged: its checksum is wrong. Nothing was changed.");
                }
                using (var archive = ZipFile.OpenRead(zip))
                {
                    var entry = archive.GetEntry("SoundPicker.exe");
                    if (entry == null || entry.Length > LargestDownload) throw new InvalidDataException("The download doesn't contain SoundPicker.exe.");
                    entry.ExtractToFile(exe);
                }
                var file2 = FileVersionInfo.GetVersionInfo(exe);
                if (file2.ProductName != "SoundPicker" || file2.FileVersion != info.VersionText + ".0")
                    throw new InvalidDataException("The download contains another version than " + info.VersionText + ".");
                return exe;
            }
            catch (Exception) { Remove(folder); throw; }
        }

        static void Remove(string folder)
        {
            try { Directory.Delete(folder, true); } catch (Exception) { }
        }

        static string OldFile { get { return Application.ExecutablePath + ".old"; } }

        // Swaps the program file and starts the new one, which waits for this one to end. Windows lets a running program's file
        // be renamed, though not replaced. When a step fails, the old file goes back to its place.
        public static void Install(string newExe)
        {
            string exe = Application.ExecutablePath, fresh = exe + ".new";
            try { File.Copy(newExe, fresh, true); }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException("SoundPicker may not write to its folder, " + Path.GetDirectoryName(exe) + ". Move it to a folder of your own, or replace the file by hand."); }
            File.Delete(OldFile);
            File.Move(exe, OldFile);
            try
            {
                File.Move(fresh, exe);
                using (Process.Start(new ProcessStartInfo(exe, AfterUpdate) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })) { }
            }
            catch (Exception)
            {
                File.Delete(exe);
                File.Move(OldFile, exe);
                throw;
            }
            finally { Remove(Path.GetDirectoryName(newExe)); }
        }

        public const string AfterUpdate = "--after-update";

        // The version from before the last update, once it has ended
        public static void RemoveOldFile()
        {
            if (!File.Exists(OldFile)) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                for (int i = 0; i < 20; i++)
                {
                    try { File.Delete(OldFile); return; }
                    catch (Exception) { Thread.Sleep(500); }
                }
            });
        }
    }

    // "Version x is available", what is new in it, and the button that installs it
    class UpdateForm : Form
    {
        readonly UpdateInfo info;
        readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(14, 6, 14, 4), Tag = Fluent.SubTextTag };
        readonly FluentButton update = Button("Update now"), later = Button("Later"), page = new FluentButton { Text = "Show on GitHub", Subtle = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(8, 0, 0, 0) };
        bool working;

        // The checked new program file, after "Update now"
        public string NewExe { get; private set; }

        public UpdateForm(UpdateInfo info, Icon icon, string warning)
        {
            this.info = info;
            SuspendLayout();
            Text = "SoundPicker update";
            if (icon != null) Icon = icon;
            Font = new Font("Segoe UI", 9f);
            Fluent.Refresh();
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(0, 12, 0, 12) };
            layout.Controls.Add(new Label { Text = "SoundPicker " + info.VersionText + " is available", AutoSize = true, Font = new Font("Segoe UI Semibold", 11f), Margin = new Padding(14, 0, 14, 2) });
            layout.Controls.Add(new Label { Text = "You have " + Program.Version + ".", AutoSize = true, Tag = Fluent.SubTextTag, Margin = new Padding(14, 0, 14, 8) });
            layout.Controls.Add(new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Size = new Size(440, 180), Margin = new Padding(14, 0, 14, 4), TabStop = false,
                Text = PlainNotes(info.Notes),
            });
            status.Text = "SoundPicker downloads the update, checks it, and restarts. Your settings are kept." + (warning == null ? "" : " " + warning);
            layout.Controls.Add(status);
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 6, 14, 0) };
            update.Primary = true;
            buttons.Controls.Add(later);
            buttons.Controls.Add(update);
            buttons.Controls.Add(page);
            layout.Controls.Add(buttons);
            Controls.Add(layout);
            AcceptButton = update;
            CancelButton = later;
            later.DialogResult = DialogResult.Cancel;
            update.Click += delegate { Download(); };
            page.Click += delegate { try { Process.Start(new ProcessStartInfo(Updater.Page) { UseShellExecute = true }); } catch (Exception) { } };
            FormClosing += (sender, e) => { if (working) e.Cancel = true; };
            Shown += delegate { Activate(); update.Focus(); };

            Fluent.Apply(this);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(true);
        }

        static FluentButton Button(string text)
        {
            return new FluentButton { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(96, 0), Margin = new Padding(8, 0, 0, 0) };
        }

        // Release notes are Markdown; the text box shows plain text
        static string PlainNotes(string notes)
        {
            var lines = (notes ?? "").Replace("\r", "").Split('\n').Select(l => l.TrimStart('#', ' ').Replace("**", "").Replace("`", ""))
                                     .Select(l => l.StartsWith("- ") ? "•  " + l.Substring(2) : l);
            string text = string.Join("\r\n", lines).Trim();
            return text.Length == 0 ? "No release notes." : text;
        }

        void Download()
        {
            if (working) return;
            working = true;
            update.Enabled = later.Enabled = false;
            status.Text = "Downloading…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string file = null, error = null;
                try { file = Updater.Download(info, percent => Report("Downloading… " + percent + " %")); }
                catch (Exception ex) { error = ex.Message; }
                BeginInvoke(new Action(delegate
                {
                    working = false;
                    update.Enabled = later.Enabled = true;
                    if (error != null) { status.Text = "Could not update: " + error; return; }
                    NewExe = file;
                    DialogResult = DialogResult.OK;
                }));
            });
        }

        void Report(string text)
        {
            BeginInvoke(new Action(delegate { if (working) status.Text = text; }));
        }
    }
}
