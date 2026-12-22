namespace LenovoHelper;

/// <summary>Click a keybind, then press the new keys. Backspace removes it and Esc cancels.</summary>
sealed class KeybindsForm : Form
{
    readonly Settings _settings;
    readonly Hotkeys _hotkeys;
    readonly Dictionary<HotAction, Button> _buttons = [];
    readonly Label _status;
    HotAction? _capturing;

    public KeybindsForm(Theme theme, Settings settings, Hotkeys hotkeys)
    {
        (_settings, _hotkeys) = (settings, hotkeys);
        Text = "Keybinds";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Look.MatchTitleBar(this, theme);
        BackColor = theme.Back;
        ForeColor = theme.Text;
        Font = Style.Body;
        int S(int pixels) => pixels * DeviceDpi / 96;

        int y = S(16);
        foreach (var action in Enum.GetValues<HotAction>())
        {
            Controls.Add(new Label { Text = Hotkey.Name(action), Bounds = new Rectangle(S(20), y, S(200), S(32)), TextAlign = ContentAlignment.MiddleLeft });
            var button = Style.Button(theme, "");
            button.Bounds = new Rectangle(S(230), y, S(190), S(32));
            button.AccessibleName = "Keybind for " + Hotkey.Name(action);
            button.Click += (_, _) => StartCapture(action);
            _buttons[action] = button;
            Controls.Add(button);
            y += S(40);
        }
        _status = new Label { Bounds = new Rectangle(S(20), y, S(400), S(44)), ForeColor = theme.Muted, Text = "Click a keybind, then press the new keys. Backspace removes it." };
        Controls.Add(_status);
        ClientSize = new Size(S(440), y + S(52));
        ShowKeys();
        Deactivate += (_, _) => EndCapture();
        FormClosed += (_, _) => EndCapture();
    }

    void ShowKeys()
    {
        foreach (var (action, button) in _buttons)
            button.Text = Hotkey.Text(_settings.Hotkeys[action]) + (_hotkeys.Failed.Contains(action) ? " (in use)" : "");
    }

    void StartCapture(HotAction action)
    {
        _capturing = action;
        _hotkeys.Unregister();
        ShowKeys();
        _buttons[action].Text = "Press keys…";
        _status.Text = "Use Ctrl or Alt with another key, or a function key. Esc cancels.";
    }

    void EndCapture()
    {
        if (_capturing is null) return;
        _capturing = null;
        _hotkeys.Register();
        if (!IsDisposed) ShowKeys();
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (_capturing is not { } action)
        {
            if (keys != Keys.Escape) return base.ProcessCmdKey(ref message, keys);
            Close();
            return true;
        }
        if (keys == Keys.Escape) { EndCapture(); _status.Text = "Cancelled"; return true; }
        var chosen = keys == Keys.Back ? Keys.None : keys;
        if (chosen != Keys.None && !Hotkey.IsUsable(chosen)) return true;
        if (chosen != Keys.None && _settings.Hotkeys.FirstOrDefault(h => h.Key != action && h.Value == chosen) is { Value: not Keys.None } taken)
        {
            _status.Text = $"{Hotkey.Text(chosen)} is already used for “{Hotkey.Name(taken.Key)}”. Press different keys.";
            return true;
        }

        var before = _settings.Hotkeys[action];
        _settings.Hotkeys[action] = chosen;
        EndCapture();
        if (_hotkeys.Failed.Contains(action))
        {
            _settings.Hotkeys[action] = before;
            _hotkeys.Register();
            _status.Text = $"Another app already uses {Hotkey.Text(chosen)}. Choose different keys.";
        }
        else
        {
            try { _settings.Save(); _status.Text = chosen == Keys.None ? "Keybind removed" : $"Saved {Hotkey.Text(chosen)}"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status.Text = $"Works until you quit, but couldn't be saved: {e.Message}"; }
        }
        ShowKeys();
        return true;
    }
}
