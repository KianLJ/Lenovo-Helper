using System.Diagnostics;
using LenovoHelper.Hardware;

namespace LenovoHelper;

/// <summary>The settings for all installed games, and for the games that need their own.</summary>
sealed class GamesForm : Form
{
    const int ContentWidth = 660, KeepCurrent = 0;

    readonly Theme _theme;
    readonly Settings _settings;
    readonly GameWatcher _watcher;
    readonly Controller _controller;
    readonly Func<List<InstalledGame>> _find;
    readonly Panel _all, _list;
    readonly Label _count, _status;
    readonly Button _add;
    List<InstalledGame> _installed = [];
    int[] _rates = [];

    public GamesForm(Theme theme, Controller controller, Settings settings, GameWatcher watcher, Func<List<InstalledGame>>? find = null)
    {
        (_theme, _controller, _settings, _watcher, _find) = (theme, controller, settings, watcher, find ?? InstalledGames.Find);
        Text = "Game profiles";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Look.MatchTitleBar(this, theme);
        BackColor = theme.Back;
        ForeColor = theme.Text;
        Font = Style.Body;
        ClientSize = new Size(S(ContentWidth + 40), S(570));

        Controls.Add(new Label
        {
            Text = "Settings apply when a game comes to the front, and your earlier ones return when it closes.",
            ForeColor = theme.Muted, Bounds = new Rectangle(S(20), S(14), S(ContentWidth), S(24)),
        });
        var all = new Switch(theme) { Text = "Use these settings for every installed game", Checked = settings.AllGames, Bounds = new Rectangle(S(20), S(46), S(ContentWidth), S(26)) };
        all.CheckedChanged += (_, _) =>
        {
            settings.AllGames = all.Checked;
            Save(all.Checked ? "On for every installed game" : "Only the games listed here");
            watcher.Update();
        };
        Controls.Add(all);
        _all = new Panel { Bounds = new Rectangle(S(20), S(78), S(ContentWidth), S(36)) };
        Controls.Add(_all);
        _count = new Label { Text = "Looking for installed games…", ForeColor = theme.Muted, Font = Style.Small, Bounds = new Rectangle(S(20), S(120), S(ContentWidth), S(22)) };
        Controls.Add(_count);

        Controls.Add(new Label { Text = "Games with their own settings", Font = Style.Title, Bounds = new Rectangle(S(20), S(156), S(ContentWidth), S(28)) });
        _list = new Panel { AutoScroll = true, Bounds = new Rectangle(S(20), S(192), S(ContentWidth), S(314)) };
        Controls.Add(_list);

        _add = Style.Button(theme, "Add games");
        _add.Enabled = false;
        _add.Bounds = new Rectangle(S(20), S(520), S(130), S(34));
        _add.Click += async (_, _) =>
        {
            var open = await Task.Run(OpenPrograms);
            if (IsDisposed) return;
            using var picker = new GamePicker(_theme, Choices(open));
            if (picker.ShowDialog(this) == DialogResult.OK) AddGames(picker.Picked);
        };
        Controls.Add(_add);
        _status = new Label { ForeColor = theme.Muted, Font = Style.Small, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Bounds = new Rectangle(S(164), S(520), S(ContentWidth - 144), S(34)) };
        Controls.Add(_status);
    }

    int S(int pixels) => pixels * DeviceDpi / 96;

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var state = _controller.ReadState();
        var installed = Task.Run(_find);
        _rates = (await state).Rates;
        if (IsDisposed) return;
        AddChoices(_all, "Every installed game", 0, _settings.AllGamesProfile, p => _settings.AllGamesProfile = p);
        ShowList();
        _installed = await installed;
        if (IsDisposed) return;
        _count.Text = _installed.Count == 0
            ? "No installed games found. You can still add a game yourself."
            : $"Found {_installed.Count} installed games. New ones are included by themselves.";
        _add.Enabled = true;
    }

    /// <summary>Installed games first, then open programs for anything no launcher lists.</summary>
    List<(string Text, GameProfile Game)> Choices(List<(string Title, string Path)> open)
    {
        int rate = _rates.LastOrDefault();
        var games = _installed.DistinctBy(g => g.Title).Select(g => (g.Title, new GameProfile("", PowerMode.Performance, rate, g.Title)));
        var programs = open.Where(o => !_installed.Any(g => g.Contains(o.Path)))
            .Select(o => (Exe: Path.GetFileName(o.Path), o.Title)).DistinctBy(o => o.Exe)
            .Select(o => ($"Open now: {o.Title} ({o.Exe})", new GameProfile(o.Exe, PowerMode.Performance, rate)));
        return [.. games.Concat(programs).Where(c => !_settings.Games.Any(g => g.IsSameGame(c.Item2)))];
    }

    static List<(string Title, string Path)> OpenPrograms()
    {
        var found = new List<(string, string)>();
        foreach (var process in Process.GetProcesses())
            using (process)
                try
                {
                    if (process.Id != Environment.ProcessId && process.MainWindowTitle is { Length: > 0 } title && process.MainModule?.FileName is { } file)
                        found.Add((title.Length > 50 ? title[..50] + "…" : title, file));
                }
                // Windows doesn't let every program be looked at, and one can close halfway through.
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return [.. found.OrderBy(f => f.Item1)];
    }

    void AddGames(List<GameProfile> games)
    {
        var added = games.Where(n => !_settings.Games.Any(g => g.IsSameGame(n))).ToList();
        if (added.Count == 0) { _status.Text = "Already in the list"; return; }
        _settings.Games.AddRange(added);
        Save(added.Count == 1 ? $"Added {added[0].Name}" : $"Added {added.Count} games");
        ShowList();
        _watcher.Update();
    }

    void ShowList()
    {
        _list.SuspendLayout();
        foreach (var old in _list.Controls.Cast<Control>().ToArray()) old.Dispose();
        _list.AutoScrollPosition = Point.Empty;
        if (_settings.Games.Count == 0)
            _list.Controls.Add(new Label { Text = "None yet. Add a game here to give it different settings from the rest.", Bounds = new Rectangle(0, S(8), S(ContentWidth - 20), S(24)) });
        for (int i = 0; i < _settings.Games.Count; i++) AddRow(_settings.Games[i], i * S(92));
        _list.ResumeLayout();
    }

    void AddRow(GameProfile game, int y)
    {
        int Index() => _settings.Games.FindIndex(g => g.IsSameGame(game));
        _list.Controls.Add(new Label { Text = game.Name, Font = Style.Title, AutoEllipsis = true, UseMnemonic = false, Bounds = new Rectangle(0, y + S(4), S(500), S(28)) });

        var remove = Style.Button(_theme, "Remove");
        remove.AccessibleName = $"Remove {game.Name}";
        remove.Bounds = new Rectangle(S(ContentWidth - 110), y + S(2), S(90), S(30));
        remove.Click += (_, _) =>
        {
            _settings.Games.RemoveAt(Index());
            Save($"Removed {game.Name}");
            _watcher.Update();
            BeginInvoke(ShowList);
        };
        _list.Controls.Add(remove);
        AddChoices(_list, game.Name, y + S(38), game.Profile, p => _settings.Games[Index()] = _settings.Games[Index()] with { Mode = p.Mode, Rate = p.Rate });
    }

    void AddChoices(Panel parent, string name, int y, Profile profile, Action<Profile> set)
    {
        void Change(Profile changed)
        {
            profile = changed;
            set(changed);
            Save("Saved");
        }

        var mode = new Choice<int>(_theme, $"{name}: power mode", [(KeepCurrent, "Leave"), ((int)PowerMode.Quiet, "Quiet"), ((int)PowerMode.Balanced, "Balanced"), ((int)PowerMode.Performance, "Performance")]);
        mode.Bounds = new Rectangle(0, y, S(370), S(34));
        mode.Select((int)(profile.Mode ?? 0), null);
        mode.Picked += m => { Change(profile with { Mode = m == KeepCurrent ? null : (PowerMode)m }); mode.Select(m, null); };
        parent.Controls.Add(mode);

        var rate = new Choice<int>(_theme, $"{name}: refresh rate", [(KeepCurrent, "Leave"), .. _rates.Select(r => (r, $"{r} Hz"))]);
        rate.Bounds = new Rectangle(S(384), y, S(ContentWidth - 404), S(34));
        rate.Select(profile.Rate, null);
        rate.Picked += r => { Change(profile with { Rate = r }); rate.Select(r, null); };
        parent.Controls.Add(rate);
    }

    void Save(string done)
    {
        try { _settings.Save(); _status.Text = done; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status.Text = $"Works until you quit, but couldn't be saved: {e.Message}"; }
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (keys != Keys.Escape) return base.ProcessCmdKey(ref message, keys);
        Close();
        return true;
    }
}

/// <summary>Picks any number of games at once.</summary>
sealed class GamePicker : Form
{
    public List<GameProfile> Picked { get; private set; } = [];

    public GamePicker(Theme theme, List<(string Text, GameProfile Game)> choices)
    {
        Text = "Add games";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Look.MatchTitleBar(this, theme);
        BackColor = theme.Back;
        ForeColor = theme.Text;
        Font = Style.Body;
        ClientSize = new Size(S(480), S(500));

        Controls.Add(new Label { Text = "Click every game you want, then choose Add.", ForeColor = theme.Muted, Bounds = new Rectangle(S(20), S(14), S(440), S(24)) });
        var list = new ListBox
        {
            AccessibleName = "Games", SelectionMode = SelectionMode.MultiSimple, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle,
            BackColor = theme.Raised, ForeColor = theme.Text, Bounds = new Rectangle(S(20), S(44), S(440), S(392)),
        };
        list.Items.AddRange([.. choices.Select(c => c.Text)]);
        Controls.Add(list);

        var add = Style.Button(theme, "Add");
        add.Bounds = new Rectangle(S(20), S(450), S(100), S(34));
        add.Click += (_, _) => Finish([.. list.SelectedIndices.Cast<int>().Select(i => choices[i].Game)]);
        Controls.Add(add);
        var browse = Style.Button(theme, "Choose a file…");
        browse.Bounds = new Rectangle(S(130), S(450), S(140), S(34));
        browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Title = "Choose the game's program", Filter = "Programs (*.exe)|*.exe" };
            if (dialog.ShowDialog(this) == DialogResult.OK) Finish([new GameProfile(Path.GetFileName(dialog.FileName), PowerMode.Performance, 0)]);
        };
        Controls.Add(browse);
        var cancel = Style.Button(theme, "Cancel");
        cancel.DialogResult = DialogResult.Cancel;
        cancel.Bounds = new Rectangle(S(360), S(450), S(100), S(34));
        Controls.Add(cancel);
        (AcceptButton, CancelButton) = (add, cancel);
    }

    int S(int pixels) => pixels * DeviceDpi / 96;

    void Finish(List<GameProfile> picked)
    {
        Picked = picked;
        DialogResult = picked.Count > 0 ? DialogResult.OK : DialogResult.Cancel;
    }
}
