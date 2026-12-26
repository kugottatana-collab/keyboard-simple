using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

// Установщик RuKeyboard для текущего пользователя, без прав администратора.
//   RuKeyboard-Setup.exe               окно установки
//   RuKeyboard-Setup.exe /S            установка без вопросов
//   Uninstall.exe /uninstall [/S]      удаление (с /S фразы и история остаются)
//   /root=<папка>                      проверочный режим: всё ставится внутрь папки
static class Setup
{
    const string AppName = "Экранная клавиатура", Link = AppName + ".lnk", Exe = "RuKeyboard.exe", Uninst = "Uninstall.exe";
    static string root;

    static string Special(Environment.SpecialFolder f, string testName)
    {
        return root == null ? Environment.GetFolderPath(f) : Path.Combine(root, testName);
    }
    static string Dir { get { return Path.Combine(Special(Environment.SpecialFolder.LocalApplicationData, "local"), @"Programs\RuKeyboard"); } }
    static string DesktopLink { get { return Path.Combine(Special(Environment.SpecialFolder.DesktopDirectory, "desktop"), Link); } }
    static string StartupLink { get { return Path.Combine(Special(Environment.SpecialFolder.Startup, "startup"), Link); } }
    static string MenuLink { get { return Path.Combine(Special(Environment.SpecialFolder.Programs, "menu"), Link); } }
    static string RegKey { get { return @"Software\Microsoft\Windows\CurrentVersion\Uninstall\RuKeyboard" + (root == null ? "" : "Test"); } }
    static string Target { get { return Path.Combine(Dir, Exe); } }

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static int Main(string[] args)
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        bool silent = false, remove = false;
        foreach (string a in args)
        {
            if (a.Equals("/S", StringComparison.OrdinalIgnoreCase)) silent = true;
            else if (a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase)) remove = true;
            else if (a.StartsWith("/root=", StringComparison.OrdinalIgnoreCase)) root = Path.GetFullPath(a.Substring(6));
        }
        try
        {
            if (remove) return Uninstall(silent) ? 0 : 2;
            if (silent) { Install(true, true); return 0; }
            Application.Run(new SetupForm());
            return 0;
        }
        catch (Exception e)
        {
            if (!silent) MessageBox.Show(e.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    public static bool Installed { get { return File.Exists(Target); } }
    public static bool HasDesktop { get { return File.Exists(DesktopLink); } }
    public static bool HasStartup { get { return File.Exists(StartupLink); } }
    public static string TargetDir { get { return Dir; } }

    public static void Install(bool desktop, bool startup)
    {
        CloseRunning();
        Directory.CreateDirectory(Dir);
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app"))
        using (FileStream f = File.Create(Target)) s.CopyTo(f);
        string self = Assembly.GetExecutingAssembly().Location, un = Path.Combine(Dir, Uninst);
        if (!string.Equals(self, un, StringComparison.OrdinalIgnoreCase)) File.Copy(self, un, true);

        // Фразы, положенные рядом с установщиком, переносятся, если своих ещё нет
        string phrases = Path.Combine(Path.GetDirectoryName(self), "phrases.txt"), own = Path.Combine(Dir, "phrases.txt");
        if (File.Exists(phrases) && !File.Exists(own)) File.Copy(phrases, own);

        Shortcut(MenuLink, true); Shortcut(DesktopLink, desktop); Shortcut(StartupLink, startup);
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RegKey))
        {
            string cmd = "\"" + un + "\" /uninstall" + (root == null ? "" : " \"/root=" + root + "\"");
            k.SetValue("DisplayName", AppName + " RuKeyboard");
            k.SetValue("DisplayIcon", Target);
            k.SetValue("DisplayVersion", "1.2");
            k.SetValue("Publisher", "kugottatana-collab");
            k.SetValue("InstallLocation", Dir);
            k.SetValue("UninstallString", cmd);
            k.SetValue("QuietUninstallString", cmd + " /S");
            k.SetValue("NoModify", 1); k.SetValue("NoRepair", 1);
        }
    }
    public static void Launch() { Process.Start(new ProcessStartInfo(Target) { WorkingDirectory = Dir, UseShellExecute = true }); }

    static bool Uninstall(bool silent)
    {
        bool personal = false;
        if (!silent)
        {
            if (MessageBox.Show("Удалить экранную клавиатуру?", AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
            if (new[] { "phrases.txt", "history.dat" }.Any(f => File.Exists(Path.Combine(Dir, f))))
                personal = MessageBox.Show("Удалить также ваши фразы и историю набора?\nВосстановить их будет нельзя.", AppName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }
        CloseRunning();
        foreach (string f in new[] { DesktopLink, StartupLink, MenuLink, Target }) if (File.Exists(f)) File.Delete(f);
        if (personal || !silent) DeleteIn("keyboard.ini");
        if (personal) { DeleteIn("phrases.txt"); DeleteIn("history.dat"); }
        Registry.CurrentUser.DeleteSubKeyTree(RegKey, false);
        if (!silent) MessageBox.Show("Клавиатура удалена.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        // Сам файл удаления ещё занят: убираем его и пустую папку чуть позже
        Process.Start(new ProcessStartInfo("cmd.exe", "/d /c ping -n 3 127.0.0.1 >nul & del \"" + Path.Combine(Dir, Uninst) + "\" & rmdir \"" + Dir + "\"")
            { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
        return true;
    }
    static void DeleteIn(string name) { string p = Path.Combine(Dir, name); if (File.Exists(p)) File.Delete(p); }

    // Закрываем только клавиатуру из папки установки; настройки она сохраняет сама
    static void CloseRunning()
    {
        foreach (Process p in Process.GetProcessesByName("RuKeyboard"))
        {
            string path; try { path = p.MainModule.FileName; } catch { continue; }
            if (!string.Equals(path, Target, StringComparison.OrdinalIgnoreCase)) continue;
            p.CloseMainWindow();
            if (!p.WaitForExit(5000)) throw new Exception("Закройте экранную клавиатуру и попробуйте ещё раз.");
        }
    }

    static void Shortcut(string path, bool create)
    {
        if (!create) { if (File.Exists(path)) File.Delete(path); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        IShellLinkW l = (IShellLinkW)new ShellLink();
        l.SetPath(Target); l.SetWorkingDirectory(Dir); l.SetDescription(AppName); l.SetIconLocation(Target, 0);
        ((IPersistFile)l).Save(path, true);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder f, int n, IntPtr d, uint flags);
        void GetIDList(out IntPtr p); void SetIDList(IntPtr p);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string s);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string s);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string s);
        void GetHotkey(out short k); void SetHotkey(short k);
        void GetShowCmd(out int c); void SetShowCmd(int c);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n, out int i);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string s, int i);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string s, uint r);
        void Resolve(IntPtr h, uint f);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string s);
    }
}

class SetupForm : Form
{
    readonly CheckBox desktop, startup, run;

    public SetupForm()
    {
        bool update = Setup.Installed;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Установка экранной клавиатуры"; Font = new Font("Segoe UI", 10); BackColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(460, 290);
        try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

        Label title = new Label { Text = "Экранная клавиатура", Font = new Font("Segoe UI Semibold", 15), Location = new Point(22, 18), Size = new Size(416, 34) };
        Label path = new Label { Text = "Папка: " + Setup.TargetDir, ForeColor = Color.DimGray, Location = new Point(24, 56), Size = new Size(412, 44), AutoEllipsis = true };
        desktop = Box("Ярлык на рабочем столе", 108, !update || Setup.HasDesktop);
        startup = Box("Запускать при входе в Windows", 142, !update || Setup.HasStartup);
        run = Box("Запустить сразу после установки", 176, true);
        Button ok = new Button { Text = update ? "Обновить" : "Установить", Location = new Point(204, 234), Size = new Size(120, 36) };
        Button cancel = new Button { Text = "Отмена", Location = new Point(334, 234), Size = new Size(104, 36), DialogResult = DialogResult.Cancel };
        cancel.Click += delegate { Close(); };
        ok.Click += delegate
        {
            ok.Enabled = false;
            try
            {
                Setup.Install(desktop.Checked, startup.Checked);
                if (run.Checked) Setup.Launch();
                else MessageBox.Show(this, "Готово. Клавиатуру можно найти в меню «Пуск».", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                Close();
            }
            catch (Exception e) { MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); ok.Enabled = true; }
        };
        Controls.AddRange(new Control[] { title, path, desktop, startup, run, ok, cancel });
        AcceptButton = ok; CancelButton = cancel;
        ResumeLayout(true);
#if TEST
        Shown += delegate { Timer t = new Timer(); t.Interval = 500; t.Tick += delegate { t.Stop(); using (Bitmap b = new Bitmap(Width, Height)) { DrawToBitmap(b, new Rectangle(0, 0, Width, Height)); b.Save(Environment.GetEnvironmentVariable("SHOT")); } Close(); }; t.Start(); };
#endif
    }
    static CheckBox Box(string text, int y, bool on) { return new CheckBox { Text = text, Checked = on, Location = new Point(26, y), Size = new Size(410, 28) }; }
}
