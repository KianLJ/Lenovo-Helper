using System.Diagnostics;
using System.Xml.Linq;
using LenovoHelper;
using LenovoHelper.Hardware;
using LenovoHelper.Taskbar;

// No argument: logic tests. --shots <folder>: draw every window. --live: read this laptop. --measure closed|open|background|games: CPU use.
// --taskbar: swap the real taskbar for a few seconds, then crash the bar on purpose. --tray: click the arrow for real. --windows <picture>: open, switch and close real windows. --bar: CPU use. None of these changes a hardware setting.
static class Tests
{
    static int _failed;

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        switch (args.FirstOrDefault())
        {
            case "--shots": Shots(args[1]); break;
            case "--live": Live(); break;
            case "--taskbar": RealTaskbar(); break;
            case "--tray": TrayIcons(); break;
            case "--bar": MeasureBar(); break;
            case "--where":
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                using var bar = new BarForm(Theme.Of(true), Pin.Read());
                void Say(string step) => Console.WriteLine($"{step}: visible {bar.Visible} {bar.Bounds} topmost {(GetWindowLongPtr(bar.Handle, -20) & 8) != 0} ours {IsOurs(bar.PointToScreen(new Point(1774, 24)))}");
                bar.Show(); Say("shown"); bar.Top -= 300; Pump(200); Say("moved"); bar.TrackWindows(); Pump(300); Say("tracking");
                bar.ShowStatus(new(PowerMode.Balanced, false, true, 61, GpuState.Awake, 48, 80)); Pump(200); Say("status");
                break;
            }
            case "--drag":
                Dragging();
                break;
            case "--windows": RealWindows(args[1]); break;
            case "--measure": Measure(args[1]); break;
            default: Logic().GetAwaiter().GetResult(); break;
        }
        return _failed;
    }

    static void Check(bool ok, string name)
    {
        Console.WriteLine($"{(ok ? "pass" : "FAIL")}  {name}");
        if (!ok) _failed++;
    }

    static string TempSettings() => Path.Combine(Path.GetTempPath(), $"lenovo-helper-test-{Guid.NewGuid():N}", "settings.json");

    static async Task Logic()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var path = TempSettings();
        try
        {
            var laptop = new FakeLaptop();
            var controller = new Controller(laptop, new Settings(path));
            Check((await controller.SetMode(PowerMode.Performance)).Ok && laptop.Mode == PowerMode.Performance, "mode is set and read back");
            Check((await controller.ToggleRefreshRate()).Text == "60 Hz" && laptop.Rate == 60, "refresh rate toggles");
            Check((await controller.BatterySaver()).Ok && laptop is { Mode: PowerMode.Quiet, Rate: 60 }, "battery saver sets quiet and 60 Hz");

            Check(!(await new Controller(new FakeLaptop { Battery = laptop.Battery with { Percent = 100 } }, new Settings(path)).ChargeToFullOnce()).Ok, "charge once is refused when already full");
            laptop.Battery = laptop.Battery with { Percent = 90, Charging = true };
            Check((await controller.ChargeToFullOnce()).Ok && !laptop.Limit, "charge once turns the limit off");
            Check(new Settings(path).ChargeToFullOnce, "charge once survives a restart");
            var restarted = new Controller(laptop, new Settings(path));
            laptop.Battery = laptop.Battery with { Percent = 90, Charging = true };
            Check(await restarted.FinishFullCharge() is null && !laptop.Limit, "limit stays off until full");
            laptop.Battery = laptop.Battery with { Percent = 96.8, Charging = false };
            Check(await restarted.FinishFullCharge() is null && !laptop.Limit, "96.8% right after plugging in isn't full yet");
            Check(Controller.IsFull(laptop.Battery, settled: true) && !Controller.IsFull(laptop.Battery with { Percent = 80 }, settled: true) && !Controller.IsFull(laptop.Battery with { Charging = true }, settled: true), "stopped at 95% or above counts as full once settled");
            laptop.Battery = laptop.Battery with { Percent = 100, Charging = false };
            Check(await restarted.FinishFullCharge() is { Ok: true } && laptop.Limit, "limit returns when full");
            Check(!new Settings(path).ChargeToFullOnce, "charge once is cleared afterwards");
            Check(!(Controller.IsFull(laptop.Battery with { OnMains = false })), "unplugged never counts as full");

            laptop.Battery = laptop.Battery with { Percent = 90 };
            Check((await restarted.ChargeToFullOnce()).Ok, "charge once can be used again");
            await restarted.SetChargeLimit(true);
            Check(!new Settings(path).ChargeToFullOnce, "changing the limit by hand cancels charge once");

            laptop.KeyLock = true;
            Check((await controller.SetKeyboardLight(KeyboardLight.Low)).Ok && laptop.Light == KeyboardLight.Low, "keyboard light is set");
            Check((await controller.SetKeyboardColor(Color.FromArgb(1, 2, 3))).Ok && laptop.KeyColor.ToArgb() == Color.FromArgb(1, 2, 3).ToArgb(), "keyboard colour is set");
            Check(LenovoLaptop.PackColor(Color.FromArgb(255, 0, 4)) == unchecked((int)4278452479) && LenovoLaptop.UnpackColor(unchecked((int)4278452479)).ToArgb() == Color.FromArgb(255, 0, 4).ToArgb(), "keyboard colours use Windows' format");
            Check((await controller.SetGpuMode(GpuMode.Hybrid)).Text == "GPU mode: Hybrid", "auto to hybrid needs no restart");
            Check((await controller.SetGpuMode(GpuMode.Dedicated)).Text.Contains("Restart") && (await controller.SetGpuMode(GpuMode.Auto)).Text.Contains("Restart"), "NVIDIA only asks for a restart, both ways");
            laptop.Mode = PowerMode.Balanced; laptop.Rate = 165;
            Check((await controller.ApplyProfile(new Profile(PowerMode.Quiet, 60), "On battery")).Text == "On battery: Quiet, 60 Hz" && laptop is { Mode: PowerMode.Quiet, Rate: 60 }, "a power profile applies both settings");
            Check((await controller.ApplyProfile(new Profile(null, 75), "Plugged in")).Ok && laptop is { Mode: PowerMode.Quiet, Rate: 60 }, "a profile leaves alone what it doesn't cover");
            Check((await controller.RestoreDefaults()).Ok && !laptop.KeyLock && laptop is { Mode: PowerMode.Balanced, Rate: 165, Limit: false }, "defaults restored");
            laptop.IgnoreChanges = true;
            Check(!(await controller.SetMode(PowerMode.Quiet)).Ok, "a change the laptop ignores is reported as failed");

            Check(ChargeLimit.IsOn(0b100000) && !ChargeLimit.IsOn(0b100) && ChargeLimit.IsRapid(0b100), "charge state bits");
            Check(!Hotkey.IsUsable(Keys.A) && !Hotkey.IsUsable(Keys.Shift | Keys.A) && Hotkey.IsUsable(Keys.F9) && Hotkey.IsUsable(Keys.Control | Keys.A) && !Hotkey.IsUsable(Keys.Control | Keys.ControlKey), "keybinds need Ctrl, Alt or a function key");
            Check(Hotkey.Text(Keys.Control | Keys.Alt | Keys.D1) == "Ctrl+Alt+1", "keybind text");

            var settings = new Settings(path);
            settings.Hotkeys[HotAction.Quiet] = Keys.None;
            settings.Save();
            Check(new Settings(path).Hotkeys[HotAction.Quiet] == Keys.None, "a removed keybind stays removed");
            File.WriteAllText(path, """{"Hotkeys":{"Quiet":65,"Nonsense":1}}""");
            Check(new Settings(path).Hotkeys[HotAction.Quiet] == (Keys.Control | Keys.Alt | Keys.D1), "an unusable saved keybind falls back to the default");
            Check(new Settings(path) is { AutoSwitch: false, History: false, HeatAlerts: false, OnBattery: { Mode: PowerMode.Quiet, Rate: 60 } }, "settings from version 1 load with version 2 features off");
            var saved = new Settings(path) { AutoSwitch = true, OnMains = new Profile(null, 0), HeatAlerts = true };
            saved.Save();
            Check(new Settings(path) is { AutoSwitch: true, HeatAlerts: true, OnMains: { Mode: null, Rate: 0 } }, "version 2 settings are saved");
            File.WriteAllText(path, """{"OnMains":{"Mode":9,"Rate":-5}}""");
            Check(new Settings(path).OnMains == new Profile(PowerMode.Balanced, 165), "an invalid profile falls back to the default");
            File.WriteAllText(path, "{broken");
            Check(new Settings(path).Hotkeys.Count == 8, "a broken settings file gives defaults");
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }

        var history = LaptopHistory("""<R xmlns="x"><HistoryEntry LocalStartDate="2025-10-20T01:38:00" FullChargeCapacity="58079"/><HistoryEntry LocalStartDate="2025-10-27T01:38:00" FullChargeCapacity="0"/></R>""");
        Check(history is [{ Date: "2025-10-20", Full: 58.079 }], "battery history skips empty entries");
        UpdateRules();
        CurveRules();
        await CustomRules();
        TaskbarRules();
        await GameRules();
        InstalledGameRules();
        HeatRules();
        SamplerRules();
        WatcherRules();
    }

    static void TaskbarRules()
    {
        var screen = new Rectangle(0, 0, 1920, 1080);
        Check(BarForm.IsFullScreen(screen, screen, "Game") && !BarForm.IsFullScreen(new Rectangle(-8, -8, 1936, 1048), screen, "Browser") && !BarForm.IsFullScreen(screen, screen, "Progman"), "full screen means covering the whole screen, and the desktop doesn't count");
        var list = System.Text.Encoding.Unicode.GetBytes("xFirefox.lnk\0yyFile Explorer.lnk\0").Prepend((byte)1).ToArray();
        Check(Pin.Order([@"C:\p\Apple.lnk", @"C:\p\File Explorer.lnk", @"C:\p\Firefox.lnk"], list).Select(p => p.Name).SequenceEqual(["Firefox", "File Explorer", "Apple"]), "pinned apps keep their taskbar order");

        Check(OpenWindows.HasButton(0, false) && !OpenWindows.HasButton(0, true) && !OpenWindows.HasButton(0x80, false) && OpenWindows.HasButton(0x40080, true), "tool windows and dialogs get no button unless they ask for one");
        const string discord = @"C:\u\Discord\Discord.exe", browser = @"C:\b\browser.exe";
        Check(Pin.Matches(browser, "", "B", new(browser, null)) && Pin.Matches(browser, "", "B", new(@"C:\x.exe", "b")) && !Pin.Matches(browser, "", "B", new(browser, "SomeWebsite")), "a window finds its pin by identity, then by program");
        Check(Pin.Matches(discord, "--processStart Discord.exe", "D", new(@"C:\u\Discord\app-1.0\Discord.exe", null)) && !Pin.Matches(discord, "", null, new(@"C:\u\DiscordOther\Discord.exe", null)), "an app behind a starter finds its pin");
        Check(Pin.Matches("", "", "Microsoft.Windows.Explorer", new(App.Explorer, null)) && !Pin.Matches("", "", null, new(null, null)), "Explorer windows find their pin, and unknown ones find none");
        var charmap = Path.Combine(Environment.SystemDirectory, "charmap.exe");
        var link = Path.Combine(Path.GetTempPath(), $"LenovoHelper.{Guid.NewGuid():N}.lnk");
        try
        {
            Pin[] three = [new(@"C:\p\A.lnk"), new(@"C:\p\B.lnk"), new(@"C:\p\A.lnk", own: true)];
            Check(Pin.Arrange([.. three], ["own/A.lnk", "B.lnk"], []).SequenceEqual([three[2], three[1], three[0]]), "pins follow the chosen order, and new ones go last");
            Check(Pin.Arrange([.. three], [], ["A.lnk"]).SequenceEqual([three[1], three[2]]), "a pin from Windows can be hidden without its namesake");
            Check(Shell.WriteShortcut(link, charmap) && Shell.ReadShortcut(link).Target.Equals(charmap, StringComparison.OrdinalIgnoreCase) && new Pin(link).Owns(new(charmap, null)), "a new pin points to its app");
            using var icon = new Pin(link).Icon();
            Check(icon is not null, "a new pin has an icon");
        }
        finally { File.Delete(link); }

        var name = $"LenovoHelper.Test.{Guid.NewGuid():N}";
        System.IO.Pipes.NamedPipeClientStream? bar = null;
        int off = 0;
        List<string> failed = [];
        using var host = new TaskbarHost(SynchronizationContext.Current!, () => bar = new(".", name, System.IO.Pipes.PipeDirection.InOut), name);
        host.TurnedOff += () => off++;
        host.Failed += failed.Add;
        void Connect() { Check(host.Start() is null, "the taskbar link opens"); bar!.Connect(2000); Pump(200); }

        Connect();
        bar!.Write("something else\n"u8);
        Pump(200);
        Check(host.Running && off == 0, "unknown words from the bar are ignored");
        bar.Write("off\n"u8);
        Pump(200);
        Check(!host.Running && off == 1 && failed.Count == 0, "the bar can turn itself off");
        bar.Dispose();
        Connect();
        bar!.Dispose();
        Pump(200);
        Check(!host.Running && failed.Count == 1, "a crashed bar is noticed");
        FeedRules();
        Connect();
        host.Stop();
        Check(bar!.ReadByte() == -1, "stopping closes the bar's end");
        Pump(200);
        Check(off == 1 && failed.Count == 1, "stopping on purpose isn't reported as a crash");
        bar.Dispose();
    }

    [System.Runtime.InteropServices.DllImport("user32")] static extern void mouse_event(uint flags, int x, int y, int data, nuint extra);

    [System.Runtime.InteropServices.DllImport("user32")] static extern bool GetWindowRect(nint window, out Rectangle edges);

    // Windows fills in right and bottom where Rectangle has width and height.
    static Point TitleBar(nint window) => GetWindowRect(window, out var r) ? new Point((r.Left + r.Width) / 2, r.Top + 15) : default;

    static void Click(Control control, uint down = 2) => ClickAt(control.PointToScreen(new Point(control.Width / 2, control.Height / 2)), down);

    static void MeasureBar()
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        using var bar = new BarForm(Theme.Of(Theme.DarkTaskbar()), Pin.Read());
        bar.Show();
        bar.Top -= 300;
        bar.TrackWindows();
        Pump(3000);
        using var me = Process.GetCurrentProcess();
        var start = me.TotalProcessorTime;
        Pump(30_000);
        me.Refresh();
        double used = (me.TotalProcessorTime - start).TotalMilliseconds;
        Console.WriteLine($"bar: {used:0} ms CPU in 30 s = {used / 300 / Environment.ProcessorCount:0.000}% of the whole CPU, test loop included; {me.PrivateMemorySize64 / 1048576} MB");
        bar.Close();
    }

    [System.Runtime.InteropServices.DllImport("user32")] static extern nint WindowFromPoint(Point at);
    [System.Runtime.InteropServices.DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [System.Runtime.InteropServices.DllImport("user32", EntryPoint = "GetWindowLongPtrW")] static extern nint GetWindowLongPtr(nint window, int index);

    // Real clicks may only reach windows that belong to the test, never what the person has open.
    static bool IsOurs(Point at)
    {
        GetWindowThreadProcessId(WindowFromPoint(at), out uint id);
        if (id == Environment.ProcessId) return true;
        using var process = Process.GetProcessById((int)id);
        return process.ProcessName == "charmap";
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
    [System.Runtime.InteropServices.DllImport("user32")] static extern bool GetLastInputInfo(ref LastInput input);

    static Point? _put;
    static bool _disturbed;

    // The person's own mouse would make these checks fail for no reason, so that is told apart from a real failure.
    static void MoveMouse(Point to)
    {
        if (_put is { } put && Cursor.Position != put) _disturbed = true;
        Cursor.Position = to;
        _put = to;
    }

    static bool WaitUntilIdle()
    {
        const int idleMs = 4000, giveUpMs = 40000;
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < giveUpMs; Thread.Sleep(250))
        {
            var input = new LastInput { Size = 8 };
            if (GetLastInputInfo(ref input) && unchecked((uint)Environment.TickCount - input.Time) >= idleMs) return true;
        }
        return false;
    }

    static void ClickAt(Point at, uint down = 2)
    {
        if (!IsOurs(at)) throw new InvalidOperationException($"Something else covers {at}, so the test stopped before clicking.");
        var mouse = Cursor.Position;
        MoveMouse(at);
        mouse_event(down, 0, 0, 0, 0);
        Pump(60);
        mouse_event(down * 2, 0, 0, 0, 0);
        Pump(60);
        MoveMouse(mouse);
        Pump(700);
    }

    [System.Runtime.InteropServices.DllImport("user32")] static extern bool IsIconic(nint window);
    [System.Runtime.InteropServices.DllImport("user32")] static extern nint GetForegroundWindow();

    static ContextMenuStrip? OpenMenu()
    {
        ContextMenuStrip? found = null;
        foreach (ProcessThread t in Process.GetCurrentProcess().Threads)
            EnumThreadWindows((uint)t.Id, (h, _) => { if (Control.FromHandle(h) is ContextMenuStrip { Visible: true } s) found = s; return true; }, 0);
        return found;
    }

    static void DragTo(BarItem item, BarItem onto, bool before)
    {
        const uint down = 2, up = 4;
        Point from = item.PointToScreen(new Point(item.Width / 2, item.Height / 2)), to = onto.PointToScreen(new Point(before ? 2 : onto.Width - 2, onto.Height / 2));
        if (!IsOurs(from)) throw new InvalidOperationException($"Something else covers {from}, so the test stopped before dragging.");
        var mouse = Cursor.Position;
        MoveMouse(from);
        mouse_event(down, 0, 0, 0, 0);
        Pump(60);
        const int steps = 12;
        for (int i = 1; i <= steps; i++) { MoveMouse(new Point(from.X + (to.X - from.X) * i / steps, from.Y)); Pump(20); }
        mouse_event(up, 0, 0, 0, 0);
        Pump(100);
        MoveMouse(mouse);
        Pump(300);
    }

    // Every pin here opens Character Map, so a drag that goes wrong as a click does no harm.
    static void Dragging()
    {
        if (!WaitUntilIdle()) { Check(false, "the mouse or keyboard was in use all the time, so nothing was tested"); return; }
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var before = Process.GetProcessesByName("charmap").Select(p => p.Id).ToHashSet();
        Process[] Opened() => [.. Process.GetProcessesByName("charmap").Where(p => !before.Contains(p.Id))];
        string real = Pin.Folder;
        Pin.Folder = Directory.CreateTempSubdirectory("lenovo-helper-pins").FullName;
        try
        {
            var pins = Directory.CreateDirectory(Path.Combine(Pin.Folder, "Pins"));
            var charmap = Path.Combine(Environment.SystemDirectory, "charmap.exe");
            foreach (var name in new[] { "One", "Two", "Three" }) { Shell.WriteShortcut(Path.Combine(pins.FullName, name + ".lnk"), charmap); Thread.Sleep(20); }
            List<Pin> Own() => [.. Pin.Read().Where(p => p.Own)];
            using var bar = new BarForm(Theme.Of(Theme.DarkTaskbar()), Own());
            bar.Show();
            bar.Top -= 300;
            Pump(200);
            BarItem Named(string name) => bar.Controls.OfType<BarItem>().Single(i => i.AccessibleName == name);
            string Shown() => string.Join(" ", bar.Controls.OfType<BarItem>().Where(i => i.Dock == DockStyle.None && i.Shown).OrderBy(i => i.Left).Select(i => i.AccessibleName));
            Check(Shown() == "Start One Two Three", $"pins start in the order they were added ({Shown()})");
            DragTo(Named("One"), Named("Three"), before: false);
            Check(Shown() == "Start Two Three One", $"a pin can be dragged to the end ({Shown()})");
            DragTo(Named("Three"), Named("Two"), before: true);
            Check(Shown() == "Start Three Two One", $"and to the front ({Shown()})");
            Check(Named("Three").Left == Named("Start").Right && Named("One").Left == Named("Two").Right, "a dropped button lines up again");
            Check(Own().Select(p => p.Name).SequenceEqual(["Three", "Two", "One"]), "the order is still there after a restart");
            Check(Opened().Length == 0, "dragging doesn't open the app");

            Click(Named("Two"), 8);
            Check(OpenMenu()?.Items[0].Text == "Unpin", "a right click on a pin offers to unpin it");
            OpenMenu()?.Items[0].PerformClick();
            Pump(300);
            Check(Shown() == "Start Three One" && Own().Count == 2, $"unpinning removes it ({Shown()})");

            if (Pin.Read().Find(p => !p.Own) is { } windowsPin)
            {
                int files = Directory.GetFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"), "*.lnk").Length;
                Check(windowsPin.Remove() && Pin.Read().All(p => p.Own || p.Name != windowsPin.Name), "a pin from Windows can be unpinned here");
                Check(Directory.GetFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"), "*.lnk").Length == files, "and stays pinned in Windows");
            }

            using Form a = new() { Text = "Drag test A", Size = new(300, 200) }, b = new() { Text = "Drag test B", Size = new(300, 200) };
            bar.TrackWindows();
            a.Show();
            Pump(500);
            b.Show();
            Pump(500);
            DragTo(Named(b.Text), Named("Three"), before: true);
            Check(Shown().StartsWith("Start Drag test B Three One"), $"an open window can go in front of the pins ({Named(b.Text).Left})");
            a.Close();
            Pump(400);
            Check(Shown().StartsWith("Start Drag test B Three One"), "and stays there when another closes");
        }
        catch (Exception e) when (e is InvalidOperationException or NullReferenceException) { Check(false, e.Message); }
        finally
        {
            if (_put is { } put && Cursor.Position != put) _disturbed = true;
            if (_disturbed) Console.WriteLine("MOVED the mouse was used during the test, so these results do not count");
            foreach (var p in Opened()) { p.CloseMainWindow(); p.Dispose(); }
            Directory.Delete(Pin.Folder, recursive: true);
            Pin.Folder = real;
        }
    }

    // Uses Character Map, because it keeps nothing and asks nothing. Closes only the copies it opened.
    static void RealWindows(string picture)
    {
        if (!WaitUntilIdle()) { Check(false, "the mouse or keyboard was in use all the time, so nothing was tested"); return; }
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var before = Process.GetProcessesByName("charmap").Select(p => p.Id).ToHashSet();
        Process[] Opened() => [.. Process.GetProcessesByName("charmap").Where(p => !before.Contains(p.Id))];
        using var bar = new BarForm(Theme.Of(Theme.DarkTaskbar()), Pin.Read());
        bar.Show();
        bar.Top -= 300;
        bar.TrackWindows();
        BarItem[] Items() => [.. bar.Controls.OfType<BarItem>().Where(i => i.IsWindow)];
        try
        {
            Pump(300);
            var existing = Items();
            using var own = new Form { Text = "Lenovo Helper test A", StartPosition = FormStartPosition.CenterScreen, Size = new(300, 200) };
            own.Show();
            Pump(500);
            BarItem? Mine() => Items().Except(existing).SingleOrDefault(i => i.AccessibleName!.StartsWith("Lenovo Helper test"));
            Check(Mine() is not null, "a new window gets a button");
            own.Text = "Lenovo Helper test B";
            Pump(300);
            Check(Mine()?.AccessibleName == own.Text, "the button follows the title");
            own.Close();
            Pump(400);
            Check(Mine() is null, "a closed window loses its button");

            List<string> said = [];
            bar.Say += said.Add;
            bar.ShowStatus(new(PowerMode.Balanced, false, true, 61, GpuState.Awake, 48, 80));
            BarItem Named(string name) => bar.Controls.OfType<BarItem>().Single(i => i.AccessibleName == name);
            Click(Named("CPU temperature"));
            Click(Named("Power mode"));
            Check(OpenMenu()?.Items.Cast<ToolStripMenuItem>().Select(i => (i.Text, i.Checked)).SequenceEqual([("Quiet", false), ("Balanced", true), ("Performance", false)]) == true, "the power mode button lists the modes and ticks the current one");
            OpenMenu()?.Items[0].PerformClick();
            Pump(300);
            Check(said.SequenceEqual(["dashboard", "mode 1"]), "a reading asks for the dashboard, and a mode asks for that mode");

            said.Clear();
            void Answer(string word) { if (word.StartsWith(BarWords.More)) bar.ShowStatus(new(PowerMode.Balanced, false, true, 61, GpuState.Awake, 48, 80, Details: new Details(word[BarWords.More.Length..], "Test", "61 °C", "Note", [("Load", "7%")]).ToText())); }
            bar.Say += Answer;
            DetailsCard? Shown() => Application.OpenForms.OfType<DetailsCard>().SingleOrDefault(c => c.Visible);
            var start = Cursor.Position;
            MoveMouse(Named("CPU temperature").PointToScreen(new Point(28, 24)));
            Pump(800);
            Check(Shown() is not null && said.SequenceEqual(["more cpu"]), "resting on a reading opens its card");
            if (Shown() is { } card) { using var image = new Bitmap(card.Width, card.Height + 70); using var g = Graphics.FromImage(image); g.CopyFromScreen(card.Location, Point.Empty, image.Size); image.Save(Path.ChangeExtension(picture, ".details.png")); }
            MoveMouse(Named("Battery").PointToScreen(new Point(28, 24)));
            Pump(200);
            Check(Shown() is not null && said.SequenceEqual(["more cpu", "more battery"]), "the next reading changes the card at once");
            MoveMouse(start);
            Pump(600);
            Check(Shown() is null && said[^1] == "less", "the card goes when the mouse leaves");
            bar.Say -= Answer;

            bar.ShowStatus(new(PowerMode.Balanced, false, true, 61, GpuState.Awake, 48, 80, false, true));
            Pump(100);
            int first = Named("Start").Left, last = Items().Max(i => i.Right);
            Check(Math.Abs(first - (bar.Width - last)) <= 1, "centred apps leave the same room on both sides");

            using (Process.Start("charmap.exe")) Pump(1500);
            var item = Items().Except(existing).Single();
            nint window = Opened().Single().MainWindowHandle;
            if (GetForegroundWindow() != window) Click(item);
            Check(GetForegroundWindow() == window && item.InFront, "the front window is marked");
            Click(item);
            Check(IsIconic(window) && !item.InFront, "a click on the front window minimises it");
            Click(item);
            Check(!IsIconic(window) && GetForegroundWindow() == window, "another click brings it back");
            using (var image = new Bitmap(bar.Width, bar.Height)) { using var g = Graphics.FromImage(image); g.CopyFromScreen(bar.Location, Point.Empty, bar.Size); image.Save(picture); }
            var preview = Application.OpenForms.OfType<Preview>().SingleOrDefault();
            Check(preview is null or { Visible: false }, "no preview without the mouse");
            var home = Cursor.Position;
            MoveMouse(item.PointToScreen(new Point(item.Width / 2, item.Height / 2)));
            Pump(900);
            preview = Application.OpenForms.OfType<Preview>().SingleOrDefault();
            Check(preview is { Visible: true } && preview.Window == window, "resting on a button opens its preview");
            using (var image = new Bitmap(preview!.Width + 40, preview.Height + 70)) { using var g = Graphics.FromImage(image); g.CopyFromScreen(preview.Left - 20, preview.Top - 10, 0, 0, image.Size); image.Save(Path.ChangeExtension(picture, ".preview.png")); }
            MoveMouse(preview.PointToScreen(new Point(preview.Width / 2, preview.Height / 2)));
            Pump(500);
            Check(preview.Visible, "it stays while the mouse is on it");
            MoveMouse(home);
            Pump(600);
            Check(!preview.Visible, "it goes when the mouse leaves");
            Click(item);
            MoveMouse(item.PointToScreen(new Point(item.Width / 2, item.Height / 2)));
            Pump(900);
            Check(preview.Visible && IsIconic(window), "a minimised window has a preview too");
            using (var image = new Bitmap(preview.Width, preview.Height)) { using var g = Graphics.FromImage(image); g.CopyFromScreen(preview.Location, Point.Empty, image.Size); image.Save(Path.ChangeExtension(picture, ".minimised.png")); }
            // The click puts the mouse back where it was, and on the button that would open the preview again.
            MoveMouse(home);
            ClickAt(preview.PointToScreen(new Point(preview.Width / 2, preview.Height / 2)));
            Check(!preview.Visible, "a click on the preview closes the preview");
            Check(!IsIconic(window) && GetForegroundWindow() == window, "and opens the window");
            MoveMouse(home);
            Click(item, 0x20);
            Pump(800);
            Check(Opened().Length == 2 && Items().Except(existing).Count() == 2, "a middle click opens another one");
            Click(item, 8);
            Check(OpenMenu() is not null, "the menu opens");
            ClickAt(TitleBar(window));
            Check(OpenMenu() is null, "a click elsewhere closes the menu");
            Click(item, 8);
            Check(OpenMenu() is { Visible: true } m && m.Items.Cast<ToolStripItem>().Select(i => i.Text).SequenceEqual(["Open another window", "Pin", "Close window"]), "a right click opens the menu");
            var close = OpenMenu()!.Items[2];
            close.PerformClick();
            Pump(800);
            Check(Opened().Length == 1 && Items().Except(existing).Count() == 1, "the menu closes the window");
            var left = Items().Except(existing).Single();
            home = Cursor.Position;
            MoveMouse(left.PointToScreen(new Point(left.Width / 2, left.Height / 2)));
            Pump(900);
            var expected = left.PointToScreen(new Point(left.Width / 2, left.Height / 2));
            Check(preview.Visible, $"the last window has a preview (mouse at {Cursor.Position}, put at {expected})");
            ClickAt(preview.PointToScreen(new Point(preview.Cross.X + preview.Cross.Width / 2, preview.Cross.Y + preview.Cross.Height / 2)));
            MoveMouse(home);
            Pump(600);
            Check(Opened().Length == 0 && !preview.Visible, "the cross closes the window");
            Check(existing.All(i => Items().Contains(i)), "other windows keep their buttons");
        }
        // Caught here, because an unhandled error would skip closing the test windows.
        catch (Exception e) when (e is InvalidOperationException or NullReferenceException) { Check(false, e.Message); }
        finally
        {
            if (_put is { } put && Cursor.Position != put) _disturbed = true;
            if (_disturbed) Console.WriteLine("MOVED the mouse was used during the test, so these results do not count");
            foreach (var p in Opened()) { p.CloseMainWindow(); p.Dispose(); }
            bar.Close();
        }

        // The menu is a window of this program, found by its handle.
    }

    delegate bool ThreadWindow(nint window, nint extra);
    [System.Runtime.InteropServices.DllImport("user32")] static extern bool EnumThreadWindows(uint thread, ThreadWindow callback, nint extra);

    // Clicks with the real mouse, because Windows closes its popup by itself on some clicks.
    static void TrayIcons()
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        using var bar = new BarForm(Theme.Of(Theme.DarkTaskbar()), Pin.Read());
        bar.Show();
        // Out of the way of an installed bar, which would take the clicks.
        bar.Top -= 300;
        Pump(500);
        var arrow = bar.Controls.Cast<Control>().Single(c => c.AccessibleName == "Show hidden icons");
        void Click()
        {
            var mouse = Cursor.Position;
            Cursor.Position = arrow.PointToScreen(new Point(arrow.Width / 2, arrow.Height / 2));
            mouse_event(2, 0, 0, 0, 0);
            Pump(60);
            mouse_event(4, 0, 0, 0, 0);
            Pump(60);
            MoveMouse(mouse);
            Pump(1400);
        }
        Click();
        Check(WindowsTaskbar.TrayPopupIsOpen, "the arrow opens the tray icons");
        Pump(2000);
        Check(WindowsTaskbar.TrayPopupIsOpen, "they stay open");
        Click();
        Check(!WindowsTaskbar.TrayPopupIsOpen, "a second click closes them");
        Click();
        Check(WindowsTaskbar.TrayPopupIsOpen, "a third click opens them again");
        Click();
        bar.Close();
    }

    static void FeedRules()
    {
        var full = new BarStatus(PowerMode.Custom, true, true, 61, GpuState.Awake, 48, 80, true, true, new Details("cpu", "A, B", "61 °C", "", [("Load", "7,5%")]).ToText());
        Check(BarStatus.Parse(full.ToLine()) == full && BarStatus.Parse(new BarStatus(null, false).ToLine()) == new BarStatus(null, false), "the bar reads back what was sent");
        Check(Details.Parse(full.Details) is { Topic: "cpu", Title: "A, B", Facts: [("Load", "7,5%")] } && Details.Parse(null) is null && Details.Parse("cpu") is null, "details survive commas and symbols");
        Check(BarStatus.Parse("nonsense") is null && BarStatus.Parse("9,,,,,,,,,")?.Mode is null, "bad lines show nothing wrong");

        var name = $"LenovoHelper.Test.{Guid.NewGuid():N}";
        using var bar = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        using var laptop = new FakeLaptop();
        var settings = new Settings(TempSettings());
        using var host = new TaskbarHost(SynchronizationContext.Current!, () => { }, name);
        List<PowerMode> asked = [];
        int dashboards = 0;
        using var feed = new TaskbarFeed(laptop, settings, host, new Sampler(laptop)) { SetMode = m => { asked.Add(m); return Task.CompletedTask; } };
        feed.DashboardAsked += () => dashboards++;
        List<BarStatus> seen = [];
        async void Listen() { try { await foreach (var line in BarWords.Read(bar)) if (BarStatus.Parse(line) is { } s) seen.Add(s); } catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { } }
        void Say(string words) { bar.Write(System.Text.Encoding.ASCII.GetBytes(words)); Pump(200); }

        host.Start();
        feed.OnMode(PowerMode.Quiet);
        Check(laptop.HeatReads == 0, "nothing is read before the bar is there");
        bar.Connect(2000);
        Listen();
        Pump(400);
        Check(seen.LastOrDefault() is { Mode: PowerMode.Quiet, Readings: true, Cpu: 68 }, "a new bar gets the mode and readings at once");
        Say("mode 3\nmode 7\nmode 255\nmode x\ndashboard\n");
        Check(asked.SequenceEqual([PowerMode.Performance]) && dashboards == 1, "the bar can only pick modes that exist, and Custom only once set up");
        Say(new string('x', 5000) + "\nmode 1\n");
        Check(asked.Count == 2 && host.Running, "an endless line is dropped without harm");
        Check(laptop.GpuReads == 0 && seen[^1].Details is null, "no full readings without the mouse");
        Say("more cpu\n");
        Pump(300);
        Check(Details.Parse(seen[^1].Details) is { Topic: "cpu", Big: "68 °C", Facts.Length: > 2 }, "resting on a reading brings its details");
        Say("more battery\nmore nonsense\n");
        Check(Details.Parse(seen[^1].Details) is { Topic: "battery" }, "moving to the next one changes them at once");
        Say("less\n");
        int full2 = laptop.GpuReads;
        Pump(2500);
        Check(laptop.GpuReads == full2 && laptop.Stops > 0, "full readings stop when the mouse leaves");
        Say("more gpu\n");
        Pump(300);
        Say("hidden\n");
        int stops = laptop.Stops;
        full2 = laptop.GpuReads;
        int reads = laptop.HeatReads;
        Pump(5600);
        Check(laptop.HeatReads == reads, "nothing is read while a full-screen app hides the bar");
        Check(laptop.GpuReads == full2 && stops > 1, "hiding the bar ends the details too");
        Say("shown\n");
        Check(laptop.HeatReads == reads + 1, "readings return with the bar");
        settings.TaskbarReadings = false;
        feed.Update();
        Pump(200);
        Check(seen[^1] is { Readings: false, Cpu: null, Mode: PowerMode.Quiet }, "readings can be turned off, and the mode stays");
        reads = laptop.HeatReads;
        settings.TaskbarReadings = true;
        host.Stop();
        feed.Update();
        Pump(200);
        Check(laptop.HeatReads == reads, "nothing is read after the bar closes");
    }

    // Uses the real programs. The bar's watchdog, not this test, has to bring the Windows taskbar back.
    static void RealTaskbar()
    {
        Process[] Bars() => Process.GetProcessesByName(LenovoHelper.Taskbar.Program.ExeName);
        var exe = Path.Combine(AppContext.BaseDirectory, LenovoHelper.Taskbar.Program.ExeName + ".exe");
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var area = Screen.PrimaryScreen!.WorkingArea;
        using var host = new TaskbarHost(SynchronizationContext.Current!, () => Process.Start(exe));
        try
        {
            Check(host.Start() is null, "the bar starts");
            Pump(4000);
            Check(!WindowsTaskbar.IsVisible && Bars().Length == 2, "the Windows taskbar is hidden, and the bar and its watchdog run");
            Check(Screen.PrimaryScreen!.WorkingArea == area, "windows keep the same space");
            using (var image = new Bitmap(1920, 120)) { using var g = Graphics.FromImage(image); g.CopyFromScreen(0, Screen.PrimaryScreen.Bounds.Bottom - 48, 0, 0, new Size(1920, 48)); image.Save(Path.Combine(Path.GetTempPath(), "lenovo-helper-taskbar.png")); }
            var before = Bars().Sum(b => b.TotalProcessorTime.TotalMilliseconds);
            Pump(20_000);
            Console.WriteLine($"bar and watchdog: {Bars().Sum(b => b.TotalProcessorTime.TotalMilliseconds) - before:0} ms CPU in 20 s, {Bars().Sum(b => b.PrivateMemorySize64) / 1048576} MB");
            host.Stop();
            Pump(500);
            Check(WindowsTaskbar.IsVisible && Bars().Length == 0, "stopping brings the Windows taskbar back");

            // Without a host, only the watchdog is left to help.
            using var pipe = new System.IO.Pipes.NamedPipeServerStream(LenovoHelper.Taskbar.Program.PipeName, System.IO.Pipes.PipeDirection.InOut, 1, System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
            using var bar = Process.Start(exe);
            pipe.WaitForConnection();
            Pump(3000);
            Check(!WindowsTaskbar.IsVisible, "hidden again before the crash");
            bar.Kill();
            Pump(1500);
            Check(WindowsTaskbar.IsVisible && Bars().Length == 0, "after a crash the watchdog brings the Windows taskbar back");
        }
        finally { WindowsTaskbar.Show(); }
    }

    static void CurveRules()
    {
        var fans = new FakeLaptop().GetFanPoints()!;
        Check(fans.Minimum.SequenceEqual([1, 1, 2, 4, 5, 6, 7, 8, 9, 10]), "hot points keep Lenovo's fan speed as their minimum");
        Check(fans.Allows(FanPoints.Default) && fans.Allows([10, 10, 10, 10, 10, 10, 10, 10, 10, 10]), "the default and full speed are allowed");
        Check(!fans.Allows([1, 2, 1, 4, 5, 6, 7, 8, 9, 10]) && !fans.Allows([1, 2, 3, 3, 5, 6, 7, 8, 9, 10]) && !fans.Allows([5, 4, 4, 4, 5, 6, 7, 8, 9, 10]) && !fans.Allows([1, 2, 3]) && !fans.Allows([1, 2, 3, 4, 5, 6, 7, 8, 9, 11]), "slow, falling, short and too fast curves are refused");
        Check(fans.With(FanPoints.Default, 1, 6).SequenceEqual([1, 6, 6, 6, 6, 6, 7, 8, 9, 10]) && fans.With([5, 5, 5, 5, 5, 6, 7, 8, 9, 10], 2, 0).SequenceEqual([2, 2, 2, 5, 5, 6, 7, 8, 9, 10]), "moving a point takes the others along");
        var random = new Random(1);
        int[] steps = FanPoints.Default;
        bool always = true;
        for (int i = 0; i < 2000; i++) always &= fans.Allows(steps = fans.With(steps, random.Next(10), random.Next(-3, 15)));
        Check(always, "no way of moving points makes an unsafe curve");
        Check(LenovoLaptop.FanTable([1, 1, 2, 4, 5, 6, 7, 8, 9, 10]) is { Length: 64 } table && table.Take(26).SequenceEqual(new byte[] { 1, 0, 0, 0, 0, 0, 1, 0, 1, 0, 2, 0, 4, 0, 5, 0, 6, 0, 7, 0, 8, 0, 9, 0, 10, 0 }) && table.Skip(26).All(b => b == 0), "the firmware's table layout");
        Check(LenovoLaptop.ParseFanPoints([(255, 1, 4, fans.CpuRpm, fans.CpuCelsius), (255, 2, 5, fans.GpuRpm, fans.GpuCelsius)]) is not null
            && LenovoLaptop.ParseFanPoints([(255, 1, 4, fans.CpuRpm, fans.CpuCelsius)]) is null
            && LenovoLaptop.ParseFanPoints([(255, 1, 4, [1, 2], [50, 60]), (255, 2, 5, fans.GpuRpm, fans.GpuCelsius)]) is null, "unexpected fan data means no curve");
    }

    static async Task CustomRules()
    {
        // The numbers this laptop reports, with a firmware maximum above what Lenovo itself uses.
        static (uint, int, int, int) Row(uint id, uint mode, int min, int max, int normal) => (id | mode << 8, min, max, normal);
        List<(uint, int, int, int)> data = [];
        foreach (var (id, min, max, own, lenovo) in new[] { (0x01010000u, 60, 167, 125, 162), (0x01020000u, 50, 100, 70, 90), (0x01040000u, 85, 100, 97, 97), (0x02020000u, 35, 100, 65, 100), (0x02030000u, 75, 87, 87, 87) })
            data.AddRange([Row(id, 0xFF, min, max, own), Row(id, 3, min, max, lenovo), Row(id, 0xE0, min, max, max)]);
        List<(uint, int)> steps = [(0x0202FF00, 65), (0x0202FF00, 35), (0x0202FF00, 100), (0x0201FF00, 10)];
        var ranges = LenovoLaptop.LimitRanges(data, steps)!;
        Check(ranges[PowerLimit.CpuSustained] == new LimitRange(50, 90, 70) && ranges[PowerLimit.CpuBoost].Max == 162 && ranges[PowerLimit.CpuCelsius].Max == 97, "limits stop at what Lenovo's own modes use");
        Check(ranges[PowerLimit.GpuWatts].Allows(65) && !ranges[PowerLimit.GpuWatts].Allows(70), "GPU power only takes the firmware's steps");
        Check(LenovoLaptop.LimitRanges([.. data.Skip(1)], steps) is null, "a laptop that lacks a limit gets no Custom mode");

        var laptop = new FakeLaptop();
        var path = TempSettings();
        var settings = new Settings(path);
        var controller = new Controller(laptop, settings);
        bool mains = true;
        string? left = null;
        using var custom = new CustomMode(laptop, controller, settings, () => mains);
        custom.Left += reason => left = reason;
        Dictionary<PowerLimit, int> Limits(int sustained = 60, int gpu = 85) => new() { [PowerLimit.CpuSustained] = sustained, [PowerLimit.CpuBoost] = 100, [PowerLimit.CpuCelsius] = 90, [PowerLimit.GpuWatts] = gpu, [PowerLimit.GpuCelsius] = 80 };

        Check(!(await controller.SetMode(PowerMode.Custom)).Ok && laptop.Mode == PowerMode.Balanced, "Custom needs limits that were kept");
        Check(!(await custom.Try(Limits(sustained: 95))).Ok && !(await custom.Try(Limits(gpu: 70))).Ok && laptop is { Mode: PowerMode.Balanced, Limits.Count: 0 }, "limits outside the range never reach the laptop");
        laptop.Battery = laptop.Battery with { OnMains = false };
        Check(!(await custom.Try(Limits())).Ok && laptop.Mode == PowerMode.Balanced, "Custom is refused on battery");
        laptop.Battery = laptop.Battery with { OnMains = true };
        laptop.Stuck = PowerLimit.GpuWatts;
        var stuck = await custom.Try(Limits());
        Check(!stuck.Ok && stuck.Text.StartsWith("GPU power stayed at 1 W") && laptop.Mode == PowerMode.Balanced && custom.SecondsLeft is null, "a limit that doesn't apply goes back to Balanced");
        laptop.Stuck = null;

        Check((await custom.Try(Limits())).Ok && laptop.Mode == PowerMode.Custom && laptop.Limits[PowerLimit.CpuSustained] == 60, "a trial applies the limits");
        for (int i = 0; i < CustomMode.TrialSeconds; i++) await custom.Tick();
        Check(laptop.Mode == PowerMode.Balanced && left is not null && settings.CustomLimits is null, "a trial nobody keeps ends in Balanced");
        await custom.Try(Limits());
        await custom.CancelTrial();
        Check(laptop.Mode == PowerMode.Balanced && !custom.Keep().Ok, "a stopped trial can't be kept");
        await custom.Try(Limits());
        laptop.Mode = PowerMode.Quiet;
        for (int i = 0; i < 5; i++) await custom.Tick();
        Check(laptop.Mode == PowerMode.Quiet && custom.SecondsLeft is null, "choosing another mode ends the trial and stays");

        int[] curve = [1, 1, 5, 5, 5, 6, 7, 8, 9, 10];
        Check(laptop.Curve!.SequenceEqual(FanPoints.Default), "without a curve of your own, Lenovo's is used");
        laptop.Curve = null;
        Check(!(await custom.Try(Limits(), [1, 1, 1, 1, 1, 1, 1, 1, 1, 1])).Ok && laptop is { Mode: PowerMode.Quiet, Curve: null }, "a curve that is too slow never reaches the laptop");
        await custom.Try(Limits(), curve);
        Check(custom.Keep().Ok && laptop.Curve!.SequenceEqual(curve) && new Settings(path).FanCurve!.SequenceEqual(curve), "a kept fan curve is applied and saved");
        Check(new Settings(path).CustomLimits?[PowerLimit.GpuWatts] == 85, "kept limits are saved");
        for (int i = 0; i < 5; i++) await custom.Tick();
        Check(laptop.Mode == PowerMode.Custom, "kept limits stay on");
        laptop.Heat = (92, 51);
        await custom.Tick(); await custom.Tick();
        laptop.Heat = (80, 51);
        await custom.Tick();
        laptop.Heat = (92, 51);
        await custom.Tick(); await custom.Tick();
        Check(laptop.Mode == PowerMode.Custom, "short heat spikes are fine");
        await custom.Tick();
        Check(laptop.Mode == PowerMode.Balanced, "staying past the temperature limit goes back to Balanced");
        laptop.Heat = (68, 51);
        await controller.SetMode(PowerMode.Custom);
        mains = false;
        await custom.Tick();
        Check(laptop.Mode == PowerMode.Balanced, "unplugging leaves Custom");
        Check(CustomMode.IsUnsafe(null, 50, 2000, null) && CustomMode.IsUnsafe(88, 50, 0, null) && CustomMode.IsUnsafe(60, 82, 2000, Limits()) && !CustomMode.IsUnsafe(60, null, 0, null) && !CustomMode.IsUnsafe(88, 50, 2000, null), "unreadable heat, a stopped fan and a hot GPU all count as unsafe");

        laptop.Mode = PowerMode.Custom;
        using (new TrayApp(laptop, settings)) Pump(500);
        Check(laptop.Mode == PowerMode.Balanced, "Custom left on by a crash is switched off at start");
        using (new TrayApp(laptop, settings)) { Pump(500); laptop.Mode = PowerMode.Custom; }
        Check(laptop.Mode == PowerMode.Balanced, "quitting leaves Custom");
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }

    static void InstalledGameRules()
    {
        var root = Path.Combine(Path.GetTempPath(), $"lenovo-helper-test-{Guid.NewGuid():N}");
        string Write(string path, string text)
        {
            path = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }
        string Manifest(string name, int state, string folder) => $"\"AppState\" {{ \"name\" \"{name}\" \"StateFlags\" \"{state}\" \"installdir\" \"{folder}\" }}";
        try
        {
            var library = Path.Combine(root, "Library");
            Write(@"steamapps\libraryfolders.vdf", $"\"path\"\t\t\"{library.Replace(@"\", @"\\")}\"");
            Write(@"Library\steamapps\appmanifest_1.acf", Manifest("A \\\"Quoted\\\" Game", 6, "Quoted"));
            Write(@"Library\steamapps\appmanifest_2.acf", Manifest("Half Downloaded", 1538, "Half"));
            Write(@"Library\steamapps\appmanifest_3.acf", Manifest("Wallpaper Engine", 4, "wallpaper_engine"));
            Write(@"Library\steamapps\appmanifest_4.acf", "damaged");
            Check(InstalledGames.Steam(root).SequenceEqual([new InstalledGame("A \"Quoted\" Game", Path.Combine(library, @"steamapps\common\Quoted"))]), "Steam: finds installed games in other libraries, and nothing else");

            Write(@"Epic\1.item", """{"DisplayName":"Game","InstallLocation":"C:/Epic/Game/","AppCategories":["public","games"]}""");
            Write(@"Epic\2.item", """{"DisplayName":"Engine","InstallLocation":"C:/Epic/UE","AppCategories":["engines"]}""");
            Write(@"Epic\3.item", "{");
            Check(InstalledGames.Epic(Path.Combine(root, "Epic")).SequenceEqual([new InstalledGame("Game", @"C:\Epic\Game")]), "Epic: finds games, not Unreal Engine");

            Write(@"Xbox\1234\Content\MicrosoftGame.config", """<Game><Identity Name="Studio.Game"/><ShellVisuals DefaultDisplayName="Named Game"/></Game>""");
            Directory.CreateDirectory(Path.Combine(root, "Xbox", "GameSave"));
            var xbox = InstalledGames.Xbox(Path.Combine(root, "Xbox")).ToList();
            Check(xbox is [{ Title: "Named Game" }] && xbox[0].Contains(@"C:\Program Files\WindowsApps\Studio.Game_1.0_x64__abc\game.exe"), "Xbox: finds games under either folder");
        }
        finally { Directory.Delete(root, true); }
        Check(InstalledGames.IsGame("VALORANT", "Riot Games, Inc") && !InstalledGames.IsGame("Riot Client", "Riot Games, Inc") && !InstalledGames.IsGame("Notepad++", "Someone"), "launchers and other programs aren't games");
        var game = new InstalledGame("Game", @"C:\Games\One");
        Check(game.Contains(@"c:\games\one\bin\x.exe") && !game.Contains(@"C:\Games\One Two\x.exe"), "a similar folder name isn't the same game");
    }

    static async Task GameRules()
    {
        var laptop = new FakeLaptop();
        var path = TempSettings();
        var settings = new Settings(path) { AutoSwitch = true };
        bool mains = true;
        var session = new GameSession(new Controller(laptop, settings), settings, () => mains, 50);
        var game = new GameProfile("game.exe", PowerMode.Performance, 60);

        await session.Start(game);
        Check(laptop is { Mode: PowerMode.Performance, Rate: 60 }, "a game gets its settings");
        await session.End();
        Check(laptop is { Mode: PowerMode.Balanced, Rate: 165 }, "earlier settings return when it closes");

        await session.Start(game);
        laptop.Mode = PowerMode.Quiet;
        await session.End();
        Check(laptop is { Mode: PowerMode.Quiet, Rate: 165 }, "a mode changed by hand during the game stays");

        laptop.Mode = PowerMode.Balanced;
        await session.Start(game);
        var ending = session.End();
        await session.Start(game);
        await ending;
        Check(laptop.Mode == PowerMode.Performance, "a launcher restarting the game doesn't switch back in between");
        await session.End();
        Check(laptop is { Mode: PowerMode.Balanced, Rate: 165 }, "the original settings still return after that");

        await session.Start(game);
        mains = false;
        await session.End();
        Check(laptop is { Mode: PowerMode.Quiet, Rate: 60 }, "unplugging during a game leads to the battery settings");

        settings.Games.Add(game);
        settings.Save();
        Check(new Settings(path).Games is [{ Exe: "game.exe", Mode: PowerMode.Performance, Rate: 60 }], "games are saved");
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }

    // Uses a real window from another program, so it needs the desktop. Build servers may not give one the focus.
    static void WatcherRules()
    {
        if (Environment.GetEnvironmentVariable("CI") is not null) return;
        var settings = new Settings(TempSettings());
        settings.Games.Add(new GameProfile("charmap.exe", null, 0));
        using var watcher = new GameWatcher(settings, SynchronizationContext.Current!);
        int started = 0, ended = 0;
        watcher.Started += _ => started++;
        watcher.Ended += () => ended++;
        watcher.Update();
        using var program = Process.Start(new ProcessStartInfo("charmap.exe") { UseShellExecute = true })!;
        Pump(2500);
        Check(started == 1 && ended == 0, "a listed program is noticed when it comes to the front");
        program.Kill();
        Pump(1000);
        Check(started == 1 && ended == 1, "its closing is noticed");

        // charmap stands in for a game that a launcher installed after the app started.
        var all = new Settings(TempSettings()) { AllGames = true, AllGamesProfile = new Profile(PowerMode.Quiet, 60) };
        List<InstalledGame> installed = [];
        using var watchAll = new GameWatcher(all, SynchronizationContext.Current!, () => installed);
        GameProfile? seen = null;
        watchAll.Started += g => seen = g;
        watchAll.Update();
        Pump(300);
        installed = [new InstalledGame("Stand-in", Environment.GetFolderPath(Environment.SpecialFolder.System))];
        using var second = Process.Start(new ProcessStartInfo("charmap.exe") { UseShellExecute = true })!;
        Pump(2500);
        Check(seen is { Name: "Stand-in", Mode: PowerMode.Quiet, Rate: 60 }, "a newly installed game gets the settings for all games");
        second.Kill();
        Pump(500);
        seen = null;
        all.Games.Add(new GameProfile("", null, 0, "Stand-in"));
        using var third = Process.Start(new ProcessStartInfo("charmap.exe") { UseShellExecute = true })!;
        Pump(2500);
        Check(seen is { Mode: null, Rate: 0 }, "a game's own settings win over the ones for all games");
        third.Kill();
    }

    static void UpdateRules()
    {
        static string Json(string tag, string url, string digest) => $$"""{"tag_name":"{{tag}}","assets":[{"name":"LenovoHelper.zip","browser_download_url":"{{url}}","digest":"{{digest}}"}]}""";
        const string good = "https://github.com/KianLJ/Lenovo-Helper/releases/download/v1.2.0/LenovoHelper.zip";
        var now = new Version(1, 1, 9);
        Check(Updater.Parse(Json("v1.2.0", good, "sha256:ab"), now) == new Release(new Version(1, 2, 0), good, "ab"), "a newer release is offered");
        Check(Updater.Parse(Json("v1.1.9", good, "sha256:ab"), now) is null && Updater.Parse(Json("v1.0.0", good, "sha256:ab"), now) is null, "the same or an older release is ignored");
        Check(Updater.Parse(Json("v1.2.0", "https://example.com/x.zip", "sha256:ab"), now) is null, "a download from anywhere else is refused");
        Check(Updater.Parse(Json("v1.2.0", good, ""), now) is null, "a release without a checksum is refused");

        var root = Path.Combine(Path.GetTempPath(), $"lenovo-helper-test-{Guid.NewGuid():N}");
        string target = Path.Combine(root, "app"), source = Path.Combine(root, "new"), backup = Path.Combine(root, "old");
        string Content() => string.Join(",", Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f) + "=" + File.ReadAllText(f)).Order());
        try
        {
            Directory.CreateDirectory(target);
            Directory.CreateDirectory(Path.Combine(source, "sub"));
            File.WriteAllText(Path.Combine(target, "a"), "1");
            File.WriteAllText(Path.Combine(target, "gone"), "1");
            File.WriteAllText(Path.Combine(source, "a"), "2");
            File.WriteAllText(Path.Combine(source, "sub", "b"), "2");
            Check(Updater.Swap(target, source, backup) && Content() == "a=2,b=2", "an update replaces every file");
            Updater.Restore(target, backup);
            Check(Content() == "a=1,gone=1", "the old version can be put back");
            using (File.Open(Path.Combine(source, "sub", "b"), FileMode.Open, FileAccess.Read, FileShare.None))
                Check(!Updater.Swap(target, source, backup) && Content() == "a=1,gone=1", "a failed copy leaves the old version in place");
        }
        finally { Directory.Delete(root, true); }
    }

    static void HeatRules()
    {
        var settings = new Settings(TempSettings()) { HeatAlerts = true, History = true };
        using var recorder = new Recorder(new FakeLaptop(), settings);
        int alerts = 0;
        recorder.TooHot += _ => alerts++;
        void Feed(double? cpu, int times) { for (int i = 0; i < times; i++) recorder.Add(new Reading(cpu, null, 0, 40)); }
        Feed(97, 2); Feed(80, 1); Feed(97, 2);
        Check(alerts == 0, "a short hot spell gives no alert");
        Feed(97, 20);
        Check(alerts == 1, "a long hot spell alerts once");
        Feed(null, 1); Feed(97, 3);
        Check(alerts == 2, "a new hot spell alerts again");
        Feed(70, 100);
        Check(recorder.Points.Count == Recorder.Minutes, "history keeps one hour");
        settings.History = settings.HeatAlerts = false;
        recorder.Update();
        Check(recorder.Points.Count == 0, "turning history off clears it");
    }

    static IReadOnlyList<CapacityPoint> LaptopHistory(string xml) => LenovoLaptop.ParseCapacityHistory(XDocument.Parse(xml));

    static void SamplerRules()
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var laptop = new FakeLaptop { Battery = new FakeLaptop().Battery with { OnMains = false } };
        var sampler = new Sampler(laptop);
        int samples = 0;
        sampler.Sampled += _ => samples++;
        sampler.Open(sampler, true);
        Pump(4500);
        Check(samples >= 2 && laptop.GpuReads == 1 && laptop.GpuReleases == 1, "on battery the GPU is read once, then released");
        sampler.Close(sampler);
        Pump(100);
        int before = samples;
        Pump(2500);
        Check(samples == before && laptop.Stops > 0, "closing the last window stops every reading");
    }

    static void Pump(int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < milliseconds) { Application.DoEvents(); Thread.Sleep(10); }
    }

    static void Shots(string folder)
    {
        foreach (bool dark in new[] { true, false })
        {
            Application.SetColorMode(dark ? SystemColorMode.Dark : SystemColorMode.Classic);
            var name = dark ? "dark" : "light";
            var laptop = new FakeLaptop { Mode = dark ? PowerMode.Performance : PowerMode.Quiet };
            var settings = new Settings(TempSettings());
            var controller = new Controller(laptop, settings);
            var sampler = new Sampler(laptop);
            var theme = Theme.Of(dark);
            settings.History = true;
            using var recorder = new Recorder(laptop, settings);
            for (int i = 0; i < 45; i++) recorder.Add(new Reading(60 + 25 * Math.Sin(i / 6.0), 50, 14 + 6 * Math.Cos(i / 9.0), 40 + i / 4.0));
            Shot(new PanelForm(theme, controller, laptop, sampler), $"{folder}/panel-{name}.png");
            Shot(new DashboardForm(theme, controller, laptop, sampler, recorder), $"{folder}/dashboard-{name}.png");
            Shot(new KeybindsForm(theme, settings, new Hotkeys(settings, 0)), $"{folder}/keybinds-{name}.png");
            Shot(new AdvancedForm(theme, controller, settings, recorder, () => Task.FromResult(""), _ => null, () => { }), $"{folder}/advanced-{name}.png");
            foreach (var mode in Enum.GetValues<PowerMode>())
            {
                var bar = new BarForm(theme, Pin.Read());
                bar.ShowStatus(new(mode, true, true, 61, mode == PowerMode.Quiet ? GpuState.Asleep : GpuState.Awake, 48, 80, mode == PowerMode.Performance));
                Shot(bar, $"{folder}/taskbar-{name}-{mode}.png");
            }
            var sample = new Sample(laptop.ReadCpu(), laptop.ReadGpu(), laptop.ReadBattery(), laptop.ReadMemory(), [], []);
            foreach (var (topic, c) in new[] { ("cpu", DashboardForm.CpuContent(sample.Cpu)), ("gpu", DashboardForm.GpuContent(sample)), ("battery", DashboardForm.BatteryContent(sample.Battery)), ("asleep", DashboardForm.GpuContent(sample with { Gpu = new(GpuState.Asleep, sample.Gpu.Name) })) })
            {
                var card = new DetailsCard(theme);
                card.ShowFor(new Details(topic, c.Title, c.Big, c.Note, [.. c.Facts.Where(f => f.Label != "Used by")]), new Rectangle(1500, 700, 60, 48));
                Shot(card, $"{folder}/details-{name}-{topic}.png");
            }
            using var custom = new CustomMode(laptop, controller, settings, () => true);
            Shot(new LimitsForm(theme, controller, settings, custom), $"{folder}/limits-{name}.png");
            custom.Try(laptop.GetLimitRanges()!.ToDictionary(r => r.Key, r => r.Value.Default));
            Pump(500);
            Shot(new LimitsForm(theme, controller, settings, custom), $"{folder}/limits-trial-{name}.png");
            custom.Try(laptop.GetLimitRanges()!.ToDictionary(r => r.Key, r => r.Value.Default));
            Pump(500);
            custom.Keep();
            Shot(new PanelForm(theme, controller, laptop, sampler), $"{folder}/panel-custom-{name}.png");
            using var watcher = new GameWatcher(settings, SynchronizationContext.Current!);
            settings.AllGames = true;
            settings.Games.AddRange([new("", PowerMode.Performance, 165, "Example Game"), new("Second Example.exe", null, 60)]);
            List<InstalledGame> examples = [.. Enumerable.Range(1, 30).Select(i => new InstalledGame($"Example Game {i}", $@"C:\Games\{i}"))];
            Shot(new GamePicker(theme, [.. examples.Select(g => (g.Title, new GameProfile("", null, 0, g.Title)))]), $"{folder}/picker-{name}.png");
            Shot(new GamesForm(theme, controller, settings, watcher, () => examples), $"{folder}/games-{name}.png");
        }
    }

    static void Shot(Form form, string file)
    {
        // The panel closes itself when it loses focus, which must not cut the picture short.
        bool drawn = false;
        form.FormClosing += (_, e) => e.Cancel = !drawn;
        form.Show();
        Pump(1500);
        if (form is DashboardForm) { form.AutoScrollPosition = new Point(0, 2000); Pump(200); }
        using var image = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
        image.Save(file);
        drawn = true;
        form.Close();
    }

    static void Live()
    {
        Console.WriteLine($"Fan curve: {(LenovoLaptop.ReadFanPoints() is { } f ? $"CPU {string.Join("/", f.CpuCelsius)} C at {string.Join("/", f.CpuRpm)} rpm, GPU {string.Join("/", f.GpuCelsius)} C at {string.Join("/", f.GpuRpm)} rpm, lowest steps {string.Join("/", f.Minimum)}" : "not offered")}");
        var watch = Stopwatch.StartNew();
        var games = InstalledGames.Find();
        Console.WriteLine($"{games.Count} installed games, found in {watch.ElapsedMilliseconds} ms");
        foreach (var g in games) Console.WriteLine($"  {g.Title}  |  {g.Folder}");
        using var laptop = new LenovoLaptop();
        Console.WriteLine($"Limits: {(laptop.GetLimitRanges() is { } ranges ? string.Join(", ", ranges.Select(r => $"{r.Key} {r.Value.Min}-{r.Value.Max} (default {r.Value.Default}, now {laptop.GetLimit(r.Key)?.ToString() ?? "needs admin"}{(r.Value.Steps is { } s ? $", steps {string.Join("/", s)}" : "")})")) : "not offered")}");
        laptop.ReadCpu();
        Thread.Sleep(500);
        var cpu = laptop.ReadCpu();
        Console.WriteLine($"{cpu.Name}: {cpu.Cores} cores, {cpu.ThreadLoad.Length} threads, {cpu.EfficientThread.Count(e => e)} efficient, load {cpu.Load:0.0}%, {cpu.Mhz:0} MHz, {cpu.Celsius} C, {cpu.FanRpm} rpm");
        Console.WriteLine(laptop.ReadBattery());
        Console.WriteLine($"GPU state before reading: {laptop.GetGpuState()}");
        Console.WriteLine(laptop.ReadGpu());
        Console.WriteLine("GPU apps: " + string.Join(", ", laptop.ReadGpuApps()));
        Console.WriteLine(laptop.ReadMemory());
        Console.WriteLine("Top memory: " + string.Join(", ", laptop.ReadTopMemory(3)));
        Console.WriteLine($"Screen: {laptop.GetRefreshRate()} Hz of [{string.Join(", ", laptop.GetRefreshRates())}]");
        Console.WriteLine($"Charge limit on: {laptop.GetChargeLimit()?.ToString() ?? "unreadable"}; mode: {laptop.GetMode()?.ToString() ?? "needs admin"}; Vantage: {laptop.VantageRunning()}; keyboard light: {laptop.GetKeyboardLight()?.ToString() ?? "not found"}");
        var history = laptop.ReadCapacityHistory();
        Console.WriteLine($"History: {history.Count} entries, {history.FirstOrDefault()} to {history.LastOrDefault()}");
    }

    static void Measure(string what)
    {
        using var laptop = new LenovoLaptop();
        bool open = what == "open", background = what == "background";
        var settings = new Settings(TempSettings()) { History = background, HeatAlerts = background };
        if (what == "games") settings.AllGames = true;
        using var app = new TrayApp(laptop, settings);
        if (open) app.OpenDashboard();
        Pump(5000);
        var start = Process.GetCurrentProcess().TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        // A real message loop, as in the app: DoEvents polling would itself use CPU.
        using var stop = new System.Threading.Timer(_ => Application.Exit(), null, background ? 62_000 : 40_000, Timeout.Infinite);
        Application.Run();
        var used = Process.GetCurrentProcess().TotalProcessorTime - start;
        Console.WriteLine($"{what}: {used.TotalMilliseconds:0} ms CPU in {clock.Elapsed.TotalSeconds:0} s = {used / clock.Elapsed / Environment.ProcessorCount:0.000%} of the whole CPU; {Process.GetCurrentProcess().PrivateMemorySize64 / 1048576} MB private memory");
    }
}
