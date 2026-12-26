using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)]
    public struct UNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public UNION u; }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);

    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();

    static INPUT Key(ushort vk, ushort scan, uint flags)
    {
        INPUT i = new INPUT(); i.type = 1;
        i.u.ki.vk = vk; i.u.ki.scan = scan; i.u.ki.flags = flags;
        return i;
    }
    static INPUT Vk(int vk, bool up)
    {
        bool ext = (vk >= 0x25 && vk <= 0x28) || vk == 0x2E || vk == 0x5B;
        return Key((ushort)vk, (ushort)MapVirtualKey((uint)vk, 0), (ext ? 1u : 0u) | (up ? 2u : 0u));
    }
    // Стереть n символов и вставить текст одной посылкой
    public static void Replace(int n, string s)
    {
        List<INPUT> l = new List<INPUT>();
        for (int i = 0; i < n; i++) { l.Add(Vk(8, false)); l.Add(Vk(8, true)); }
        foreach (char c in s) { l.Add(Key(0, c, 4)); l.Add(Key(0, c, 4 | 2)); }
        if (l.Count > 0) Send(l);
    }
    static void Send(List<INPUT> l) { SendInput((uint)l.Count, l.ToArray(), Marshal.SizeOf(typeof(INPUT))); }

    public static void Text(string s)
    {
        List<INPUT> l = new List<INPUT>();
        foreach (char c in s) { l.Add(Key(0, c, 4)); l.Add(Key(0, c, 4 | 2)); }
        Send(l);
    }
    public static void Press(int vk, List<int> mods)
    {
        List<INPUT> l = new List<INPUT>();
        foreach (int m in mods) l.Add(Vk(m, false));
        l.Add(Vk(vk, false)); l.Add(Vk(vk, true));
        for (int i = mods.Count - 1; i >= 0; i--) l.Add(Vk(mods[i], true));
        Send(l);
    }
}

class KeyDef
{
    public string Label;        // служебная клавиша
    public string[] Lo, Hi;     // символы по языкам: рус, укр, англ
    public int Vk; public double W = 1;
    public Border Box; public TextBlock Main, Hint;
    public bool IsChar { get { return Lo != null; } }
}

class KeyboardWindow : Window
{
    const int SHIFT = 0x10, CTRL = 0x11, ALT = 0x12, CAPS = 0x14, WIN = 0x5B, LANG = -1;
    static readonly string[] LangNames = { "РУС", "УКР", "ENG" };
    static readonly CultureInfo Ru = new CultureInfo("ru-RU");

    static Brush B(string c) { Brush b = (Brush)new BrushConverter().ConvertFromString(c); b.Freeze(); return b; }
    static readonly Brush KeyBg = B("#FFFFFF"), FnBg = B("#F7F7F8"), PunctBg = B("#E3EEFC"),
        DownBg = B("#CFCFD4"), OnBg = B("#0067C0"), Fg = B("#1B1B1B"), HintFg = B("#6A6A6A"), Edge = B("#D3D3D8");

    public readonly List<KeyDef> Keys = new List<KeyDef>();
    readonly HashSet<int> on = new HashSet<int>();
    readonly DispatcherTimer repeat = new DispatcherTimer();
    Action repeatAction; KeyDef held;
    int lang;
    bool pinned = true;
    const double StripHeight = 38;
    readonly PhraseBook book = new PhraseBook(AppDomain.CurrentDomain.BaseDirectory);
    public readonly Grid Strip = new Grid();
    public Border PhraseButton;
    string stripKey; bool menu, clearArmed;
    string sentence = "";       // текущее предложение — для истории
    bool clean = true;          // предложение набрано целиком, без перемещений курсора
    PasswordProbe probe;
    public Border SnipButton, PinButton, AutoButton, OpacityButton;
    bool auto = true;           // автоточка и заглавные буквы
    int opacity = 100;
    string ctx = "";            // последние символы, набранные этой клавиатурой
    bool capCancelled;
    IntPtr ctxWindow; DateTime lastSpace;
    Action pending;             // символ клавиши с вариантом: уходит при отпускании
    readonly string ini = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "keyboard.ini");

    public KeyboardWindow()
    {
        Title = "Клавиатура"; WindowStyle = WindowStyle.None; AllowsTransparency = true; ResizeMode = ResizeMode.CanMinimize;
        Topmost = true; ShowActivated = false; Background = B("#ECECEF");
        FontFamily = new FontFamily("Segoe UI"); MinWidth = 520; MinHeight = 250;
        BorderBrush = B("#B5B5BB"); BorderThickness = new Thickness(1);
        Rect wa = SystemParameters.WorkArea;
        Width = Math.Min(1100, wa.Width); Height = Math.Min(400, wa.Height * 0.45) + StripHeight;
        Left = wa.Left + (wa.Width - Width) / 2; Top = wa.Bottom - Height;
        LoadSettings();
        Content = Build();
        ApplyPin(); ApplyAuto();
        repeat.Tick += delegate { repeat.Interval = TimeSpan.FromMilliseconds(40); if (repeatAction != null) repeatAction(); };
        SizeChanged += delegate { Fonts(); };
        Closing += delegate { SaveSettings(); };
        SourceInitialized += delegate
        {
            HwndSource src = (HwndSource)PresentationSource.FromVisual(this);
            // Не забирать фокус у поля ввода; при этом оставаться на панели задач
            Native.SetWindowLong(src.Handle, -20, Native.GetWindowLong(src.Handle, -20) | 0x08000000 | 0x00040000);
            src.AddHook(Hook);
            ApplyOpacity();
            // При переходе в другое окно набранный раньше текст больше не учитываем
            DispatcherTimer watch = new DispatcherTimer(); watch.Interval = TimeSpan.FromMilliseconds(300);
            watch.Tick += delegate { if (CheckWindow() | book.ReloadOwn()) Refresh(); }; watch.Start();
        };
        Refresh();
    }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x0021 || msg == 0x024B) { handled = true; return (IntPtr)3; } // MOUSEACTIVATE / POINTERACTIVATE
        return IntPtr.Zero;
    }

    static string[] Chars(string s) { string[] r = new string[s.Length]; for (int i = 0; i < r.Length; i++) r[i] = s[i].ToString(); return r; }

    void AddChars(List<KeyDef> row, string[] lo, string[] hi, int[] vk)
    {
        for (int i = 0; i < vk.Length; i++)
        {
            KeyDef k = new KeyDef(); k.Vk = vk[i]; k.Lo = new string[3]; k.Hi = new string[3];
            for (int g = 0; g < 3; g++)
            {
                k.Lo[g] = lo[g][i].ToString();
                k.Hi[g] = hi[g] == null ? k.Lo[g].ToUpper(Ru) : hi[g][i].ToString();
            }
            row.Add(k);
        }
    }
    static KeyDef Fn(string label, int vk, double w) { KeyDef k = new KeyDef(); k.Label = label; k.Vk = vk; k.W = w; return k; }
    static int[] Vks(string s, params int[] tail)
    {
        List<int> l = new List<int>(); foreach (char c in s) l.Add(c); l.AddRange(tail); return l.ToArray();
    }

    // Каждый ряд — 15.5 условных ширин
    List<List<KeyDef>> Layout()
    {
        List<List<KeyDef>> rows = new List<List<KeyDef>>();
        List<KeyDef> r = new List<KeyDef>(); rows.Add(r);
        r.Add(Fn("Esc", 0x1B, 1));
        AddChars(r, new[] { "ё1234567890-=", "'1234567890-=", "`1234567890-=" },
                    new[] { "Ё!\"№;%:?*()_+", "₴!\"№;%:?*()_+", "~!@#$%^&*()_+" }, Vks("\u00C01234567890", 0xBD, 0xBB));
        r.Add(Fn("⌫", 0x08, 1.5));

        r = new List<KeyDef>(); rows.Add(r);
        r.Add(Fn("Tab", 0x09, 1.5));
        AddChars(r, new[] { "йцукенгшщзхъ\\", "йцукенгшщзхїґ", "qwertyuiop[]\\" },
                    new[] { "ЙЦУКЕНГШЩЗХЪ/", "ЙЦУКЕНГШЩЗХЇҐ", "QWERTYUIOP{}|" }, Vks("QWERTYUIOP", 0xDB, 0xDD, 0xDC));
        r.Add(Fn("Del", 0x2E, 1));

        r = new List<KeyDef>(); rows.Add(r);
        r.Add(Fn("Caps", CAPS, 2));
        AddChars(r, new[] { "фывапролджэ", "фівапролджє", "asdfghjkl;'" },
                    new[] { null, null, "ASDFGHJKL:\"" }, Vks("ASDFGHJKL", 0xBA, 0xDE));
        r.Add(Fn("Enter", 0x0D, 2.5));

        r = new List<KeyDef>(); rows.Add(r);
        r.Add(Fn("Shift", SHIFT, 1.5));
        AddChars(r, new[] { "ячсмитьбю,.?:!", "ячсмитьбю,.?:!", "zxcvbnm/@,.?:!" },
                    new[] { "ЯЧСМИТЬБЮ;…'\"—", "ЯЧСМИТЬБЮ;…'\"—", "ZXCVBNM<>;…'\"—" },
                    Vks("ZXCVBNM", 0xBC, 0xBE, 0xBC, 0xBE, 0xBF, 0xBA, 0x31));

        r = new List<KeyDef>(); rows.Add(r);
        r.Add(Fn("Ctrl", CTRL, 1.25)); r.Add(Fn("Win", WIN, 1.25)); r.Add(Fn("Alt", ALT, 1.25));
        r.Add(Fn("", 0x20, 6.25)); r.Add(Fn("РУС", LANG, 1.5));
        r.Add(Fn("←", 0x25, 1)); r.Add(Fn("↑", 0x26, 1)); r.Add(Fn("↓", 0x28, 1)); r.Add(Fn("→", 0x27, 1));
        return rows;
    }

    UIElement Build()
    {
        DockPanel root = new DockPanel();
        Stylus.SetIsPressAndHoldEnabled(root, false); Stylus.SetIsFlicksEnabled(root, false);
        Stylus.SetIsTapFeedbackEnabled(root, false);
        DockPanel bar = new DockPanel(); bar.Height = 34; bar.Background = Brushes.Transparent;
        DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar);
        AddBarButton(bar, "✕", "Закрыть", delegate { Close(); });
        AddBarButton(bar, "—", "Свернуть", delegate { WindowState = WindowState.Minimized; });
        Border size = AddBarButton(bar, "⤡", "Потяните, чтобы изменить размер", null);
        PinButton = AddBarButton(bar, "\uE718", "", delegate { pinned = !pinned; ApplyPin(); });
        PinButton.CornerRadius = new CornerRadius(5); PinButton.Margin = new Thickness(0, 4, 0, 4);
        ((TextBlock)PinButton.Child).FontFamily = new FontFamily("Segoe MDL2 Assets");
        OpacityButton = AddBarButton(bar, "◐", "", delegate { opacity = opacity <= 55 ? 100 : opacity - 15; ApplyOpacity(); });
        AutoButton = AddBarButton(bar, "Аа", "", delegate { auto = !auto; ApplyAuto(); Refresh(); });
        AutoButton.CornerRadius = new CornerRadius(5); AutoButton.Margin = new Thickness(0, 4, 0, 4);
        PhraseButton = AddBarButton(bar, "Фразы", "Свои фразы и история набора", delegate { menu = !menu; clearArmed = false; Refresh(); });
        PhraseButton.Width = 64; PhraseButton.CornerRadius = new CornerRadius(5); PhraseButton.Margin = new Thickness(0, 4, 0, 4);
        SnipButton = AddBarButton(bar, "Скриншот", "Выделить область экрана (Win+Shift+S)", delegate { Snip(); });
        SnipButton.Width = 92; SnipButton.Background = KeyBg; SnipButton.BorderBrush = Edge; SnipButton.BorderThickness = new Thickness(1);
        SnipButton.CornerRadius = new CornerRadius(5); SnipButton.Margin = new Thickness(0, 4, 6, 4);
        Border grip = new Border(); grip.Width = 60; grip.Height = 4; grip.CornerRadius = new CornerRadius(2);
        grip.Background = B("#8A8A90"); grip.HorizontalAlignment = HorizontalAlignment.Center; bar.Children.Add(grip);
        Drag(bar, false); Drag(size, true);

        Strip.Height = StripHeight; Strip.Margin = new Thickness(5, 0, 5, 0);
        DockPanel.SetDock(Strip, Dock.Top); root.Children.Add(Strip);

        Grid g = new Grid(); g.Margin = new Thickness(5, 0, 5, 5); root.Children.Add(g);
        int n = 0;
        foreach (List<KeyDef> row in Layout())
        {
            g.RowDefinitions.Add(new RowDefinition());
            Grid rg = new Grid(); Grid.SetRow(rg, n++); g.Children.Add(rg);
            int c = 0;
            foreach (KeyDef k in row)
            {
                ColumnDefinition cd = new ColumnDefinition(); cd.Width = new GridLength(k.W, GridUnitType.Star);
                rg.ColumnDefinitions.Add(cd);
                MakeKey(k); Grid.SetColumn(k.Box, c++); rg.Children.Add(k.Box); Keys.Add(k);
            }
        }
        return root;
    }

    void ApplyPin()
    {
        Topmost = pinned;
        PinButton.Background = pinned ? OnBg : Brushes.Transparent;
        ((TextBlock)PinButton.Child).Foreground = pinned ? Brushes.White : Fg;
        PinButton.ToolTip = pinned ? "Закреплена поверх окон. Нажмите, чтобы открепить" : "Закрепить поверх окон";
    }

    void ApplyAuto()
    {
        AutoButton.Background = auto ? OnBg : Brushes.Transparent;
        ((TextBlock)AutoButton.Child).Foreground = auto ? Brushes.White : Fg;
        AutoButton.ToolTip = "Точка двойным пробелом и заглавные буквы: " + (auto ? "включены" : "выключены");
    }

    void ApplyOpacity()
    {
        Opacity = opacity / 100.0;
        OpacityButton.ToolTip = "Непрозрачность: " + opacity + "%";
    }

    bool CheckWindow()
    {
        IntPtr f = Native.GetForegroundWindow();
        if (f == ctxWindow) return false;
        ctxWindow = f; Reset(true); return true;
    }

    // Начало предложения: после Enter или после . ! ? … с пробелом.
    // Точка после одиночной буквы («т. е. », «и т. д. ») концом предложения не считается.
    static readonly Regex SentenceStart = new Regex(@"(\n|([!?…]|(?<=\w\w|[)»""])\.)[)»""]*\s)\s*$");
    bool AutoCap { get { return auto && !capCancelled && SentenceStart.IsMatch(ctx); } }

    void Typed(string s)
    {
        foreach (char c in s)
        {
            if (sentence == "" && !char.IsWhiteSpace(c)) probe = book.UseHistory ? new PasswordProbe() : null;
            ctx += c; sentence += c;
            if (char.IsWhiteSpace(c) && SentenceStart.IsMatch(ctx))
            {
                if (clean && probe != null && probe.Safe) book.Learn(sentence);
                sentence = ""; clean = true; probe = null;
            }
        }
        if (ctx.Length > 200) ctx = ctx.Substring(ctx.Length - 200);
        capCancelled = false;
    }
    void Reset(bool newField) { ctx = ""; sentence = ""; probe = null; clean = newField; }
    void Erase(int n)
    {
        ctx = ctx.Substring(0, Math.Max(0, ctx.Length - n));
        if (sentence.Length < n) clean = false;
        sentence = sentence.Substring(0, Math.Max(0, sentence.Length - n));
    }

    void Insert(Suggestion s)
    {
        Flush();
        if (CheckWindow()) { Refresh(); return; }
        string add = s.Abbr != null ? s.Text : s.Text.Substring(s.Typed);
        Native.Replace(s.Abbr != null ? s.Typed : 0, add);
        if (s.FromHistory) Typed(add);
        else
        {
            // Свои фразы в историю не попадают
            if (s.Abbr != null) Erase(s.Typed);
            ctx += add; sentence += add; clean = false; capCancelled = false;
        }
        lastSpace = DateTime.MinValue;
        on.Remove(SHIFT); Refresh();
    }

    void UpdateStrip()
    {
        PhraseButton.Background = menu ? OnBg : Brushes.Transparent;
        ((TextBlock)PhraseButton.Child).Foreground = menu ? Brushes.White : Fg;
        if (menu)
        {
            stripKey = null; ClearStrip();
            StripItem(book.UseHistory ? "Запоминание: включено" : "Запоминание: выключено", book.UseHistory ? OnBg : KeyBg,
                delegate { book.UseHistory = !book.UseHistory; probe = null; clearArmed = false; SaveSettings(); Refresh(); }, null);
            StripItem(clearArmed ? "Точно очистить? Нажмите ещё раз" : "Очистить историю (" + book.HistoryCount + ")", clearArmed ? B("#F9D5D3") : KeyBg,
                delegate { if (clearArmed) book.ClearHistory(); clearArmed = !clearArmed && book.HistoryCount > 0; Refresh(); }, null);
            StripItem("Изменить свои фразы", KeyBg, delegate
            {
                menu = false; Refresh();
                try { System.Diagnostics.Process.Start("notepad.exe", "\"" + book.OwnPath + "\""); } catch { }
            }, null);
            return;
        }
        List<Suggestion> list = book.Suggest(ctx, sentence.Trim() == "" && clean, 4);
        string key = "";
        foreach (Suggestion s in list) key += s.Text + "|" + s.Typed + "|" + s.FromHistory + "\n";
        if (key == stripKey) return;
        stripKey = key; ClearStrip();
        foreach (Suggestion item in list)
        {
            Suggestion s = item;
            Action forget = null;
            if (s.FromHistory) forget = delegate { book.Forget(s.Text); Refresh(); };
            StripItem(s.Abbr != null ? s.Abbr + " → " + s.Text : s.Text, s.FromHistory ? KeyBg : PunctBg, delegate { Insert(s); }, forget)
                .ToolTip = s.Text + (s.FromHistory ? "\nИз истории. Удерживайте, чтобы забыть" : "");
        }
    }
    void ClearStrip() { Strip.Children.Clear(); Strip.ColumnDefinitions.Clear(); }

    Border StripItem(string text, Brush bg, Action tap, Action hold)
    {
        Border b = new Border(); b.CornerRadius = new CornerRadius(5); b.Margin = new Thickness(2.5, 2, 2.5, 4);
        b.Background = bg; b.BorderBrush = Edge; b.BorderThickness = new Thickness(1); b.Padding = new Thickness(8, 0, 8, 0);
        TextBlock t = new TextBlock(); t.Text = text; t.FontSize = 14; t.TextTrimming = TextTrimming.CharacterEllipsis;
        t.Foreground = bg == OnBg ? Brushes.White : Fg;
        t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; b.Child = t;
        Strip.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(b, Strip.Children.Count); Strip.Children.Add(b);
        bool down = false; DispatcherTimer timer = new DispatcherTimer(); timer.Interval = TimeSpan.FromMilliseconds(700);
        timer.Tick += delegate { timer.Stop(); if (down && hold != null) { down = false; hold(); } };
        Action press = delegate { down = true; b.Background = DownBg; t.Foreground = Fg; if (hold != null) timer.Start(); };
        Action<bool> release = delegate(bool run) { timer.Stop(); bool go = down && run; down = false; b.Background = bg; if (go) tap(); };
        b.TouchDown += delegate(object s, TouchEventArgs e) { b.CaptureTouch(e.TouchDevice); press(); e.Handled = true; };
        b.TouchUp += delegate(object s, TouchEventArgs e) { release(true); b.ReleaseTouchCapture(e.TouchDevice); e.Handled = true; };
        b.LostTouchCapture += delegate { release(false); };
        b.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { b.CaptureMouse(); press(); e.Handled = true; };
        b.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { release(true); b.ReleaseMouseCapture(); e.Handled = true; };
        b.LostMouseCapture += delegate { release(false); };
        return b;
    }

    // Вариант при долгом нажатии: у символов — знак с угла, у букв — родственная буква
    string Alt(KeyDef k, bool up)
    {
        string lo = k.Lo[lang];
        if (!char.IsLetter(lo[0])) return up ? lo : k.Hi[lang];
        string from = lang == 0 ? "еьг" : lang == 1 ? "еіг" : "", to = lang == 0 ? "ёъґ" : "єїґ";
        int i = from.IndexOf(lo[0]);
        if (i < 0) return null;
        return up ? to[i].ToString().ToUpper(Ru) : to[i].ToString();
    }

    void Flush() { Action p = pending; pending = null; if (p != null) p(); }

    Border AddBarButton(DockPanel bar, string text, string tip, Action click)
    {
        Border b = new Border(); b.Width = 44; b.Background = Brushes.Transparent; b.ToolTip = tip;
        TextBlock t = new TextBlock(); t.Text = text; t.FontSize = 15; t.Foreground = Fg;
        t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center;
        b.Child = t; DockPanel.SetDock(b, Dock.Right); bar.Children.Add(b);
        if (click != null)
        {
            b.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; };
            b.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; click(); };
        }
        return b;
    }

    // Ручное перетаскивание: системное плохо работает у окон без активации
    void Drag(FrameworkElement el, bool resize)
    {
        Point start = new Point(); double x = 0, y = 0, w = 0, h = 0; bool active = false;
        el.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            start = PointToScreen(e.GetPosition(this)); x = Left; y = Top; w = Width; h = Height;
            active = true; el.CaptureMouse(); e.Handled = true;
        };
        el.MouseMove += delegate(object s, MouseEventArgs e)
        {
            if (!active) return;
            Vector d = PointToScreen(e.GetPosition(this)) - start;
            d = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice.Transform(d);
            if (!resize) { Left = x + d.X; Top = y + d.Y; return; }
            // Тянем правый верхний угол
            Width = Math.Max(MinWidth, w + d.X);
            double nh = Math.Max(MinHeight, h - d.Y); Top = y + h - nh; Height = nh;
        };
        el.MouseLeftButtonUp += delegate { active = false; el.ReleaseMouseCapture(); };
        el.LostMouseCapture += delegate { active = false; };
    }

    void MakeKey(KeyDef k)
    {
        k.Box = new Border(); k.Box.CornerRadius = new CornerRadius(5); k.Box.Margin = new Thickness(2.5);
        k.Box.BorderBrush = Edge; k.Box.BorderThickness = new Thickness(1, 1, 1, 2);
        Grid g = new Grid(); k.Box.Child = g;
        k.Main = new TextBlock(); k.Main.HorizontalAlignment = HorizontalAlignment.Center; k.Main.VerticalAlignment = VerticalAlignment.Center;
        k.Hint = new TextBlock(); k.Hint.Foreground = HintFg; k.Hint.Margin = new Thickness(6, 1, 0, 0);
        g.Children.Add(k.Main); g.Children.Add(k.Hint);
        // Касания обрабатываем напрямую, чтобы работал быстрый набор несколькими пальцами
        k.Box.TouchDown += delegate(object s, TouchEventArgs e) { k.Box.CaptureTouch(e.TouchDevice); Down(k); e.Handled = true; };
        k.Box.TouchUp += delegate(object s, TouchEventArgs e) { k.Box.ReleaseTouchCapture(e.TouchDevice); Up(k); e.Handled = true; };
        k.Box.LostTouchCapture += delegate { Up(k); };
        k.Box.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { k.Box.CaptureMouse(); Down(k); e.Handled = true; };
        k.Box.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { k.Box.ReleaseMouseCapture(); Up(k); e.Handled = true; };
        k.Box.LostMouseCapture += delegate { Up(k); };
    }

    bool Upper(KeyDef k)
    {
        bool letter = char.IsLetter(k.Lo[lang][0]);
        return (on.Contains(SHIFT) ^ (letter && on.Contains(CAPS))) || (letter && AutoCap);
    }

    void Down(KeyDef k)
    {
        repeat.Stop(); repeatAction = null; Flush(); CheckWindow(); held = k;
        if (k.Vk == LANG) { lang = (lang + 1) % 3; Refresh(); k.Box.Background = DownBg; return; }
        if (k.Vk == SHIFT || k.Vk == CTRL || k.Vk == ALT || k.Vk == WIN || k.Vk == CAPS)
        {
            if (k.Vk == SHIFT && AutoCap && !on.Contains(SHIFT)) capCancelled = true; // Shift отменяет автозаглавную
            else if (!on.Remove(k.Vk)) on.Add(k.Vk);
            else if (k.Vk == WIN) Native.Press(WIN, new List<int>()); // повторное нажатие — меню «Пуск»
            Refresh(); return;
        }
        List<int> mods = new List<int>();
        foreach (int m in new[] { CTRL, ALT, WIN, SHIFT }) if (on.Contains(m)) mods.Add(m);
        bool combo = on.Contains(CTRL) || on.Contains(ALT) || on.Contains(WIN);
        Action a; string alt = null;
        if (k.IsChar && !combo)
        {
            bool up = Upper(k); string s = up ? k.Hi[lang] : k.Lo[lang]; alt = Alt(k, up);
            a = delegate { Native.Text(s); Typed(s); };
        }
        else
        {
            int vk = k.Vk;
            a = delegate
            {
                Native.Press(vk, mods);
                if (vk == 0x0D) Typed("\n"); // в том числе Ctrl+Enter — отправка сообщения
                else if (combo) Reset(false);
                else if (vk == 0x20) Typed(" ");
                else if (vk == 0x08) Erase(1);
                else Reset(vk == 0x09 || vk == 0x1B);
            };
        }
        bool space = k.Vk == 0x20 && !combo;
        if (space && auto && (DateTime.UtcNow - lastSpace).TotalMilliseconds < 600 && Regex.IsMatch(ctx, @"[\w)»""] $"))
        {
            Native.Press(0x08, new List<int>()); Native.Text(". ");
            Erase(1); Typed(". "); lastSpace = DateTime.MinValue;
        }
        else if (alt != null) pending = a;
        else { a(); if (space) lastSpace = DateTime.UtcNow; }
        on.Remove(SHIFT); on.Remove(CTRL); on.Remove(ALT); on.Remove(WIN);
        Refresh(); k.Box.Background = DownBg;
        if (!combo && k.Vk != 0x1B)
        {
            if (alt == null) repeatAction = delegate { a(); lastSpace = DateTime.MinValue; };
            else repeatAction = delegate
            {
                repeat.Stop(); repeatAction = null; if (pending == null) return;
                pending = null; Native.Text(alt); Typed(alt);
                k.Main.Text = alt; k.Box.Background = OnBg; k.Main.Foreground = Brushes.White;
            };
            repeat.Interval = TimeSpan.FromMilliseconds(450); repeat.Start();
        }
    }

    // Выделение области Windows (Win+Shift+S); клавиатура на снимок не попадает
    void Snip()
    {
        IntPtr h = new WindowInteropHelper(this).Handle;
        Native.SetWindowDisplayAffinity(h, 0x11);
        DispatcherTimer t = new DispatcherTimer(); t.Interval = TimeSpan.FromMilliseconds(150);
        bool sent = false;
        t.Tick += delegate
        {
            if (!sent) { sent = true; t.Interval = TimeSpan.FromSeconds(3); Native.Press(0x53, new List<int> { WIN, SHIFT }); return; }
            t.Stop(); Native.SetWindowDisplayAffinity(h, 0);
        };
        t.Start();
    }

    void Up(KeyDef k)
    {
        if (held == k) { repeat.Stop(); repeatAction = null; held = null; Flush(); Refresh(); }
        else Paint(k);
    }

    void Paint(KeyDef k)
    {
        bool active = !k.IsChar && (on.Contains(k.Vk) || (k.Vk == SHIFT && AutoCap));
        bool punct = k.IsChar && (k.Lo[lang] == "?" || k.Lo[lang] == ":");
        k.Box.Background = active ? OnBg : punct ? PunctBg : (k.IsChar || k.Vk == 0x20) ? KeyBg : FnBg;
        k.Main.Foreground = active ? Brushes.White : Fg;
    }

    void Refresh()
    {
        foreach (KeyDef k in Keys)
        {
            if (k.IsChar)
            {
                bool up = Upper(k);
                k.Main.Text = up ? k.Hi[lang] : k.Lo[lang];
                k.Hint.Text = Alt(k, up) ?? "";
            }
            else k.Main.Text = k.Vk == LANG ? LangNames[lang] : k.Label;
            Paint(k);
        }
        UpdateStrip();
    }

    void Fonts()
    {
        double u = Math.Min((ActualHeight - 40 - StripHeight) / 5, ActualWidth / 15.5);
        foreach (KeyDef k in Keys)
        {
            k.Main.FontSize = Math.Max(9, u * (k.IsChar || k.Label.Length == 1 ? 0.38 : 0.26));
            k.Hint.FontSize = Math.Max(8, u * 0.2);
        }
    }

    void LoadSettings()
    {
        try
        {
            string[] p = File.ReadAllText(ini).Split(';'); double[] v = new double[5];
            for (int i = 0; i < 5; i++) v[i] = double.Parse(p[i], CultureInfo.InvariantCulture);
            Rect screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            // Не восстанавливать позицию, если окно окажется за экраном
            if (v[2] >= MinWidth && v[3] >= MinHeight && screen.Contains(new Point(v[0] + v[2] / 2, v[1] + 15)))
            { Left = v[0]; Top = v[1]; Width = v[2]; Height = v[3]; }
            lang = Math.Max(0, Math.Min(2, (int)v[4]));
            if (p.Length > 5) pinned = p[5].Trim() != "0";
            if (p.Length > 7) { auto = p[6].Trim() != "0"; opacity = Math.Max(55, Math.Min(100, int.Parse(p[7]))); }
            if (p.Length > 8) book.UseHistory = p[8].Trim() != "0";
            else { Height += StripHeight; Top -= StripHeight; } // настройки версии без полосы подсказок
        }
        catch { }
    }
    void SaveSettings()
    {
        try
        {
            Rect r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            File.WriteAllText(ini, string.Format(CultureInfo.InvariantCulture, "{0};{1};{2};{3};{4};{5};{6};{7};{8}", r.X, r.Y, r.Width, r.Height, lang, pinned ? 1 : 0, auto ? 1 : 0, opacity, book.UseHistory ? 1 : 0));
        }
        catch { }
    }
}

static class Program
{
    [STAThread]
    static void Main()
    {
        bool first;
        using (Mutex m = new Mutex(true, "RuKeyboard_SingleInstance", out first))
        {
            if (!first) return;
            Application app = new Application();
            KeyboardWindow w = new KeyboardWindow();
#if TEST
            SelfTest.Attach(w);
#endif
            app.Run(w);
        }
    }
}
