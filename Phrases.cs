using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

class Suggestion
{
    public string Text, Abbr;   // Abbr — сокращение, которое нужно заменить
    public int Typed;           // сколько символов уже набрано
    public bool FromHistory;
}

// Свои фразы (phrases.txt) и история набора (history.dat, зашифрована учётной записью Windows)
class PhraseBook
{
    class Entry { public string Text; public int Count; public DateTime Last; }
    const int MinCount = 2, MaxEntries = 1000;
    readonly List<KeyValuePair<string, string>> own = new List<KeyValuePair<string, string>>();
    readonly Dictionary<string, Entry> history = new Dictionary<string, Entry>();
    public readonly string OwnPath, HistoryPath;
    DateTime ownStamp;
    public bool UseHistory = true;
    public int HistoryCount { get { return history.Count; } }

    const string Sample =
@"# Свои фразы для экранной клавиатуры. Одна фраза — одна строка.
# Сокращение пишется так:  сокращение = полный текст
# Первые фразы списка видны на полосе, пока ничего не набрано.
# Сохраните файл — изменения подхватятся сами.

Добрый день!
Спасибо!
Добрый день! Подскажите, пожалуйста,
Доброго дня!
Дякую!
Хорошего дня!

спс = Спасибо!
пжл = пожалуйста
дд = Доброго дня!
";

    public PhraseBook(string dir)
    {
        OwnPath = Path.Combine(dir, "phrases.txt"); HistoryPath = Path.Combine(dir, "history.dat");
        try { if (!File.Exists(OwnPath)) File.WriteAllText(OwnPath, Sample.Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(true)); } catch { }
        ReloadOwn(); LoadHistory();
    }

    public bool ReloadOwn()
    {
        try
        {
            DateTime t = File.GetLastWriteTimeUtc(OwnPath);
            if (t == ownStamp) return false;
            string[] lines = File.ReadAllLines(OwnPath);
            ownStamp = t; own.Clear();
            foreach (string raw in lines)
            {
                string s = raw.Trim(); if (s == "" || s[0] == '#') continue;
                Match m = Regex.Match(s, @"^(\S+)\s+=\s+(.+)$");
                own.Add(m.Success ? new KeyValuePair<string, string>(m.Groups[1].Value, m.Groups[2].Value)
                                  : new KeyValuePair<string, string>(null, s));
            }
            return true;
        }
        catch { return false; }
    }

    static bool Word(char c) { return char.IsLetterOrDigit(c); }

    // typed — текст до курсора; atStart — предложение ещё не начато
    public List<Suggestion> Suggest(string typed, bool atStart, int max)
    {
        List<Suggestion> r = new List<Suggestion>();
        typed = typed.Substring(typed.LastIndexOf('\n') + 1);
        string token = Regex.Match(typed, @"\S*$").Value;
        if (token != "")
            foreach (var p in own.Where(p => p.Key != null).OrderBy(p => p.Key.Length))
                if (string.Equals(p.Key, token, StringComparison.OrdinalIgnoreCase) ||
                    (token.Length >= 2 && p.Key.StartsWith(token, StringComparison.OrdinalIgnoreCase)))
                {
                    string t = p.Value;
                    if (char.IsUpper(token[0])) t = char.ToUpper(t[0]) + t.Substring(1);
                    Add(r, new Suggestion { Text = t, Abbr = p.Key, Typed = token.Length }, max);
                }
        // Ищем самое длинное совпадение конца набранного текста с началом фразы
        for (int i = Math.Max(0, typed.Length - 150); i < typed.Length - 1 && r.Count < max; i++)
        {
            if (!Word(typed[i]) || (i > 0 && Word(typed[i - 1]))) continue;
            string part = typed.Substring(i);
            foreach (var p in own) if (p.Key == null && Fits(p.Value, part))
                Add(r, new Suggestion { Text = p.Value, Typed = part.Length }, max);
            if (UseHistory)
                foreach (Entry e in history.Values.Where(e => e.Count >= MinCount && Fits(e.Text, part))
                                                  .OrderByDescending(e => e.Count).ThenByDescending(e => e.Last))
                    Add(r, new Suggestion { Text = e.Text, Typed = part.Length, FromHistory = true }, max);
        }
        if (r.Count == 0 && atStart)
            foreach (var p in own) if (p.Key == null) Add(r, new Suggestion { Text = p.Value }, max);
        return r;
    }
    static bool Fits(string text, string part) { return text.Length > part.Length && text.StartsWith(part, StringComparison.OrdinalIgnoreCase); }
    static void Add(List<Suggestion> r, Suggestion s, int max)
    {
        if (r.Count < max && !r.Any(x => string.Equals(x.Text, s.Text, StringComparison.OrdinalIgnoreCase))) r.Add(s);
    }

    // Запоминаем только фразы из двух и более слов, без длинных чисел и смеси букв с цифрами (коды, пароли)
    public static bool Learnable(string s)
    {
        return s.Length >= 8 && s.Length <= 200 && Regex.Matches(s, @"\p{L}{2,}").Count >= 2
            && !Regex.IsMatch(s, @"\d{4,}|\p{L}\d|\d\p{L}|@");
    }

    public void Learn(string s)
    {
        s = s.Trim();
        if (!UseHistory || !Learnable(s)) return;
        if (own.Any(p => string.Equals(p.Value, s, StringComparison.OrdinalIgnoreCase))) return;
        string key = s.ToLowerInvariant(); Entry e;
        if (!history.TryGetValue(key, out e)) history[key] = e = new Entry();
        e.Text = s; e.Count++; e.Last = DateTime.UtcNow;
        if (history.Count > MaxEntries)
            foreach (string k in history.OrderBy(p => p.Value.Count).ThenBy(p => p.Value.Last).Take(MaxEntries / 10).Select(p => p.Key).ToList())
                history.Remove(k);
        SaveHistory();
    }
    public void Forget(string s) { if (history.Remove(s.ToLowerInvariant())) SaveHistory(); }
    public void ClearHistory()
    {
        history.Clear();
        try { File.Delete(HistoryPath); } catch { SaveHistory(); }
    }

    void LoadHistory()
    {
        try
        {
            string all = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(HistoryPath), null, DataProtectionScope.CurrentUser));
            foreach (string line in all.Split('\n'))
            {
                string[] p = line.Split(new[] { '\t' }, 3); if (p.Length < 3) continue;
                history[p[2].ToLowerInvariant()] = new Entry { Count = int.Parse(p[0]), Last = new DateTime(long.Parse(p[1]), DateTimeKind.Utc), Text = p[2] };
            }
        }
        catch { }
    }
    void SaveHistory()
    {
        try
        {
            string all = string.Join("\n", history.Values.Select(e => e.Count + "\t" + e.Last.Ticks + "\t" + e.Text));
            File.WriteAllBytes(HistoryPath, ProtectedData.Protect(Encoding.UTF8.GetBytes(all), null, DataProtectionScope.CurrentUser));
        }
        catch { }
    }
}

// Проверка поля пароля в фоне, чтобы не задерживать набор
class PasswordProbe
{
    volatile bool safe;     // true только когда точно известно, что поле обычное
    public bool Safe { get { return safe; } }
    public PasswordProbe()
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            try { safe = !System.Windows.Automation.AutomationElement.FocusedElement.Current.IsPassword; } catch { }
        });
    }
}
