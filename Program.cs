using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

static class Program
{
    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.Run(new Browser());
    }
}

class Tab
{
    public WebView2 View;
    public Panel Head;
    public Button Title;
}

class Browser : Form
{
    static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyBrowser");
    static readonly string Marks = Path.Combine(Dir, "bookmarks.txt");
    static readonly string Hist = Path.Combine(Dir, "history.txt");

    readonly FlowLayoutPanel strip = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, WrapContents = false, BackColor = Color.FromArgb(222, 225, 230) };
    readonly TableLayoutPanel bar = new TableLayoutPanel { Dock = DockStyle.Top, Height = 36, ColumnCount = 6, BackColor = Color.White };
    readonly Panel pages = new Panel { Dock = DockStyle.Fill };
    readonly TextBox address = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly List<Tab> tabs = new List<Tab>();
    readonly HashSet<string> blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "doubleclick.net", "googlesyndication.com", "googleadservices.com", "adservice.google.com",
        "google-analytics.com", "adnxs.com", "taboola.com", "outbrain.com", "criteo.com",
        "scorecardresearch.com", "an.yandex.ru", "mc.yandex.ru", "adfox.ru" };
    CoreWebView2Environment env;
    Tab current;

    public Browser()
    {
        Text = "MyBrowser";
        Size = new Size(1100, 700);
        WindowState = FormWindowState.Maximized;
        Directory.CreateDirectory(Dir);

        // Свой список: файл blocklist.txt рядом с программой, один домен в строке
        var extra = Path.Combine(Application.StartupPath, "blocklist.txt");
        if (File.Exists(extra))
            foreach (var l in File.ReadLines(extra))
                if (l.Trim().Length > 0) blocked.Add(l.Trim());

        for (int i = 0; i < 6; i++)
            bar.ColumnStyles.Add(i == 3 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.Absolute, 36));
        bar.Controls.Add(Btn("←", () => current?.View.CoreWebView2?.GoBack()), 0, 0);
        bar.Controls.Add(Btn("→", () => current?.View.CoreWebView2?.GoForward()), 1, 0);
        bar.Controls.Add(Btn("⟳", () => current?.View.CoreWebView2?.Reload()), 2, 0);
        bar.Controls.Add(address, 3, 0);
        bar.Controls.Add(Btn("☆", AddBookmark), 4, 0);
        bar.Controls.Add(Btn("⋮", ShowMenu), 5, 0);

        address.KeyDown += (s, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Go(address.Text.Trim());
        };

        Controls.Add(pages);
        Controls.Add(bar);
        Controls.Add(strip);
        strip.Controls.Add(Btn("+", () => NewTab()));

        Load += async (s, e) =>
        {
            try
            {
                env = await CoreWebView2Environment.CreateAsync(null, Dir);
                NewTab();
            }
            catch (WebView2RuntimeNotFoundException)
            {
                MessageBox.Show("Установите Microsoft Edge WebView2 Runtime и запустите программу снова.");
                Close();
            }
        };
    }

    static Button Btn(string text, Action click)
    {
        var b = new Button { Text = text, Width = 30, Height = 30, FlatStyle = FlatStyle.Flat };
        b.FlatAppearance.BorderSize = 0;
        b.Click += (s, e) => click();
        return b;
    }

    async void NewTab(string url = "https://www.google.com", CoreWebView2NewWindowRequestedEventArgs request = null)
    {
        if (env == null) return;
        var deferral = request?.GetDeferral();
        var t = new Tab
        {
            View = new WebView2 { Dock = DockStyle.Fill },
            Head = new Panel { Width = 200, Height = 30 },
            Title = Btn("Новая вкладка", () => { })
        };
        t.Title.Dock = DockStyle.Fill;
        t.Title.AutoEllipsis = true;
        t.Title.Click += (s, e) => Select(t);
        t.Title.MouseUp += (s, e) => { if (e.Button == MouseButtons.Middle) CloseTab(t); };
        var x = Btn("×", () => CloseTab(t));
        x.Dock = DockStyle.Right;
        t.Head.Controls.Add(t.Title);
        t.Head.Controls.Add(x);
        tabs.Add(t);
        strip.Controls.Add(t.Head);
        strip.Controls.SetChildIndex(t.Head, tabs.Count - 1);
        pages.Controls.Add(t.View);
        Select(t);

        await t.View.EnsureCoreWebView2Async(env);
        var core = t.View.CoreWebView2;

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (s, e) =>
        {
            if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u) && IsBlocked(u.Host))
                e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
        };
        core.NewWindowRequested += (s, e) => { e.Handled = true; NewTab(null, e); };
        core.DocumentTitleChanged += (s, e) => t.Title.Text = core.DocumentTitle;
        core.SourceChanged += (s, e) => { if (t == current) address.Text = core.Source; };
        core.NavigationCompleted += (s, e) =>
        {
            if (!e.IsSuccess || !core.Source.StartsWith("http")) return;
            File.AppendAllText(Hist, Line(core.DocumentTitle, core.Source));
        };
        core.ContainsFullScreenElementChanged += (s, e) => FullScreen(core.ContainsFullScreenElement);
        t.View.KeyDown += (s, e) => e.Handled = Shortcut(e.KeyData);

        if (request != null) { request.NewWindow = core; deferral.Complete(); }
        else core.Navigate(url);
    }

    void Select(Tab t)
    {
        current = t;
        t.View.BringToFront();
        foreach (var o in tabs) o.Head.BackColor = o == t ? Color.White : strip.BackColor;
        address.Text = t.View.CoreWebView2?.Source ?? "";
    }

    void CloseTab(Tab t)
    {
        int i = tabs.IndexOf(t);
        if (i < 0) return;
        tabs.RemoveAt(i);
        strip.Controls.Remove(t.Head);
        pages.Controls.Remove(t.View);
        t.View.Dispose();
        t.Head.Dispose();
        if (tabs.Count == 0) Close();
        else if (t == current) Select(tabs[Math.Min(i, tabs.Count - 1)]);
    }

    bool IsBlocked(string host)
    {
        while (host.Contains("."))
        {
            if (blocked.Contains(host)) return true;
            host = host.Substring(host.IndexOf('.') + 1);
        }
        return false;
    }

    void Go(string text)
    {
        if (text.Length == 0 || current?.View.CoreWebView2 == null) return;
        bool hasScheme = text.StartsWith("http://") || text.StartsWith("https://");
        string url = hasScheme ? text
            : text.Contains(".") && !text.Contains(" ") ? "https://" + text
            : "https://www.google.com/search?q=" + Uri.EscapeDataString(text);
        try { current.View.CoreWebView2.Navigate(url); }
        catch (ArgumentException) { MessageBox.Show("Неверный адрес"); }
    }

    static string Line(string title, string url) =>
        title.Replace('\t', ' ').Replace('\n', ' ') + "\t" + url + Environment.NewLine;

    void AddBookmark()
    {
        var core = current?.View.CoreWebView2;
        if (core == null) return;
        File.AppendAllText(Marks, Line(core.DocumentTitle, core.Source));
        MessageBox.Show("Добавлено в закладки");
    }

    ToolStripMenuItem Links(string name, string file)
    {
        var item = new ToolStripMenuItem(name);
        if (File.Exists(file))
            foreach (var line in File.ReadLines(file).Reverse().Take(25))
            {
                var p = line.Split('\t');
                if (p.Length == 2)
                    item.DropDownItems.Add(p[0].Length > 60 ? p[0].Substring(0, 60) : p[0], null, (s, e) => Go(p[1]));
            }
        return item;
    }

    void ShowMenu()
    {
        menu.Items.Clear();
        menu.Items.Add(Links("Закладки", Marks));
        menu.Items.Add(Links("История", Hist));
        menu.Items.Add("Загрузки (Ctrl+J)", null, (s, e) => current?.View.CoreWebView2?.OpenDefaultDownloadDialog());
        menu.Items.Add("Очистить историю", null, (s, e) => File.Delete(Hist));
        menu.Items.Add("Изменить закладки", null, (s, e) =>
        {
            if (File.Exists(Marks)) System.Diagnostics.Process.Start("notepad.exe", "\"" + Marks + "\"");
        });
        menu.Show(Cursor.Position);
    }

    void FullScreen(bool on)
    {
        strip.Visible = bar.Visible = !on;
        WindowState = FormWindowState.Normal;
        FormBorderStyle = on ? FormBorderStyle.None : FormBorderStyle.Sizable;
        WindowState = FormWindowState.Maximized;
    }

    bool Shortcut(Keys k)
    {
        if (k == (Keys.Control | Keys.T)) NewTab();
        else if (k == (Keys.Control | Keys.W)) BeginInvoke(new Action(() => CloseTab(current)));
        else if (k == (Keys.Control | Keys.L)) { address.Focus(); address.SelectAll(); }
        else if (k == (Keys.Control | Keys.D)) BeginInvoke(new Action(AddBookmark));
        else if (k == (Keys.Control | Keys.J)) current?.View.CoreWebView2?.OpenDefaultDownloadDialog();
        else return false;
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        Shortcut(keyData) || base.ProcessCmdKey(ref msg, keyData);
}
