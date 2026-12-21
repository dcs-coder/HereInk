using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace HereInk
{
    internal sealed class InkOptions
    {
        internal int FixMs = 2000, HoldMs = 600, ToggleMs = 600;
        // Dialog state only. The application manages the Windows startup entry.
        internal int LaunchMode; // 0 manual, 1 tray at login, 2 when Skydive starts
        internal bool SwapButtons;
        internal string[] Keys = { "Ctrl+Alt+Q", "Ctrl+Alt+J", "Ctrl+Alt+D", "Ctrl+Alt+P", "Ctrl+Alt+N" };
        private static readonly string[] Names = { "切换日常画笔", "全部清除", "双光标", "固定上一笔", "打开图形圆盘" };
        private static readonly string[] Ids = { "draw", "clear", "dual", "pin", "shapes" };
        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HereInk", "controls.txt");

        // Win32 modifier bits, without MOD_NOREPEAT. Never register a plain
        // character as a global hotkey. Keep display and storage unambiguous.
        internal static bool Parse(string s, out uint mods, out uint vk)
        {
            mods = vk = 0;
            if (String.IsNullOrWhiteSpace(s)) return false;
            string[] fields = s.Split('+');
            if (fields.Length < 2 || fields.Length > 4) return false;
            uint mask = 0;
            for (int i = 0; i < fields.Length - 1; ++i)
            {
                string name = fields[i].Trim().ToUpperInvariant();
                uint bit = name == "ALT" ? 1u : name == "CTRL" || name == "CONTROL" ? 2u : name == "SHIFT" ? 4u : 0u;
                if (bit == 0 || (mask & bit) != 0) return false;
                mask |= bit;
            }
            string key = fields[fields.Length - 1].Trim().ToUpperInvariant();
            int n;
            if (key.Length == 1 && ((key[0] >= 'A' && key[0] <= 'Z') || (key[0] >= '0' && key[0] <= '9')))
                vk = key[0];
            else if (key.Length >= 2 && key.Length <= 3 && key[0] == 'F' && key[1] != '0' &&
                     Int32.TryParse(key.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out n) && n >= 1 && n <= 12)
                vk = (uint)(0x6F + n);
            else return false;
            mods = mask;
            return true;
        }

        private static string Format(uint mods, uint vk)
        {
            string key = vk > 0x6F ? "F" + (vk - 0x6F).ToString(CultureInfo.InvariantCulture) : ((char)vk).ToString();
            return ((mods & 2) != 0 ? "Ctrl+" : "") + ((mods & 1) != 0 ? "Alt+" : "") +
                   ((mods & 4) != 0 ? "Shift+" : "") + key;
        }

        private static bool ValidMs(int ms, int min, int max) { return ms == 0 || (ms >= min && ms <= max); }

        // Validate into a separate key array so a cancelled edit can never
        // mutate the application's current shortcuts.
        private static string Normalize(string[] keys, out string[] result)
        {
            result = new string[Names.Length];
            if (keys == null || keys.Length != result.Length) return "请为每项操作指定快捷键。";
            for (int i = 0; i < keys.Length; ++i)
            {
                uint mods, vk;
                if (!Parse(keys[i], out mods, out vk)) return "请重新设置「" + Names[i] + "」的组合键。";
                result[i] = Format(mods, vk);
                for (int j = 0; j < i; ++j)
                    if (result[i] == result[j])
                        return "「" + Names[j] + "」和「" + Names[i] + "」都使用了 " + result[i] + "，请修改其中一项。";
            }
            return null;
        }

        internal static InkOptions Load() { return ReadFile(FilePath); }
        internal static InkOptions ReadFile(string path)
        {
            var result = new InkOptions();
            var raw = (string[])result.Keys.Clone();
            try
            {
                if (!File.Exists(path)) return result;
                foreach (string line in File.ReadAllLines(path))
                {
                    int at = line.IndexOf('=');
                    if (at < 1) continue;
                    string k = line.Substring(0, at).Trim();
                    string v = line.Substring(at + 1).Trim();
                    int index = Array.IndexOf(Ids, k);
                    if (index >= 0) { raw[index] = v; continue; }
                    if (k == "swap") { result.SwapButtons = v == "1"; continue; }
                    int ms;
                    if (!Int32.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out ms)) continue;
                    if (k == "fixMs" && ValidMs(ms, 500, 10000)) result.FixMs = ms;
                    if (k == "holdMs" && ValidMs(ms, 300, 3000)) result.HoldMs = ms;
                    if (k == "toggleMs" && ValidMs(ms, 300, 3000)) result.ToggleMs = ms;
                }
                string[] normalized;
                if (Normalize(raw, out normalized) == null) result.Keys = normalized;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return result;
        }

        internal void Save() { WriteFile(FilePath); }
        internal void WriteFile(string path)
        {
            if (!ValidMs(FixMs, 500, 10000) || !ValidMs(HoldMs, 300, 3000) || !ValidMs(ToggleMs, 300, 3000))
                throw new ArgumentOutOfRangeException("时间设置超出允许范围。");
            string[] normalized;
            string error = Normalize(Keys, out normalized);
            if (error != null) throw new ArgumentException(error);
            var lines = new string[4 + Ids.Length];
            lines[0] = "fixMs=" + FixMs.ToString(CultureInfo.InvariantCulture);
            lines[1] = "holdMs=" + HoldMs.ToString(CultureInfo.InvariantCulture);
            lines[2] = "toggleMs=" + ToggleMs.ToString(CultureInfo.InvariantCulture);
            lines[3] = SwapButtons ? "swap=1" : "swap=0";
            for (int i = 0; i < Ids.Length; ++i) lines[4+i] = Ids[i] + "=" + normalized[i];
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            Directory.CreateDirectory(folder);
            string temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                try
                {
                    using (var writer = new StreamWriter(file, new UTF8Encoding(false), 1024, true))
                        foreach (string line in lines) writer.WriteLine(line);
                    file.Flush(true);
                }
                catch { file.Dispose(); File.Delete(temporary); throw; }
            }
            try
            {
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal static Window CreateWindow(InkOptions current, Func<InkOptions, string> apply)
        {
            if (current == null) throw new ArgumentNullException("current");
            if (apply == null) throw new ArgumentNullException("apply");
            return new Editor(current, apply);
        }

        private sealed class Editor : Window
        {
            private static SolidColorBrush ColorBrush(byte r, byte g, byte b)
            {
                var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
                brush.Freeze();
                return brush;
            }
            private static readonly Brush Navy = ColorBrush(24, 34, 52), PanelFill = ColorBrush(34, 48, 70),
                Ink = ColorBrush(246, 249, 253), Muted = ColorBrush(183, 199, 222), Line = ColorBrush(65, 84, 109),
                Mint = ColorBrush(144, 234, 213), Alert = ColorBrush(255, 189, 142), FieldFill = ColorBrush(18, 28, 45);
            private readonly Func<InkOptions, string> apply;
            private readonly TextBox[] bindings = new TextBox[Names.Length];
            private readonly TextBox fix = new TextBox { Name = "FixDelay" }, hold = new TextBox { Name = "HoldDelay" },
                                     toggle = new TextBox { Name = "ToggleDelay" };
            private readonly CheckBox fixOn = new CheckBox { Name = "FixOn" }, holdOn = new CheckBox { Name = "HoldOn" },
                                      toggleOn = new CheckBox { Name = "ToggleOn" },
                                      swap = new CheckBox { Name = "Swap" };
            private readonly TextBlock message = Label("", 12.5, Alert);
            private readonly TextBlock mapping = Label("", 13, Ink);
            private readonly RadioButton[] launch = new RadioButton[3];
            private readonly Button save;

            private static TextBlock Label(string value, double size, Brush color)
            {
                return new TextBlock { Text = value, FontSize = size, Foreground = color, VerticalAlignment = VerticalAlignment.Center };
            }
            private static Button ActionButton(string name, string caption, int width, Brush fill, Brush color)
            {
                var body = new FrameworkElementFactory(typeof(Border));
                body.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
                body.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
                var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
                presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
                presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
                body.AppendChild(presenter);
                var template = new ControlTemplate(typeof(Button)) { VisualTree = body };
                var over = new Trigger { Property = IsMouseOverProperty, Value = true };
                over.Setters.Add(new Setter(OpacityProperty, .81));
                template.Triggers.Add(over);
                var button = new Button { Name = name, Content = caption, Width = width, Height = 34,
                    Cursor = Cursors.Hand, Template = template, FontSize = 13.5, FontWeight = FontWeights.SemiBold,
                    Background = fill, Foreground = color };
                return button;
            }
            private static Border Field(TextBox box, string name, int width)
            {
                box.Foreground = Ink;
                box.Background = FieldFill;
                box.BorderThickness = new Thickness(0);
                box.CaretBrush = Mint;
                box.FontFamily = new FontFamily("Segoe UI");
                box.FontSize = 14;
                box.FontWeight = FontWeights.SemiBold;
                box.HorizontalContentAlignment = HorizontalAlignment.Center;
                box.VerticalContentAlignment = VerticalAlignment.Center;
                box.TextAlignment = TextAlignment.Center;
                box.ContextMenu = null;
                InputMethod.SetIsInputMethodEnabled(box, false);
                AutomationProperties.SetName(box, name);
                var frame = new Border { Child = box, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1),
                    Width = width, Height = 30, Padding = new Thickness(5, 1, 5, 1), BorderBrush = Line, Background = FieldFill };
                box.GotKeyboardFocus += delegate { frame.BorderBrush = Mint; box.SelectAll(); };
                box.LostKeyboardFocus += delegate { frame.BorderBrush = Line; };
                return frame;
            }
            private static void Configure(CheckBox check, string text)
            {
                check.Content = text;
                check.Foreground = Ink;
                check.Cursor = Cursors.Hand;
                check.VerticalAlignment = VerticalAlignment.Center;
                check.VerticalContentAlignment = VerticalAlignment.Center;
            }
            private static StackPanel Section(StackPanel parent, string title)
            {
                var heading = Label(title, 13, Mint);
                heading.FontWeight = FontWeights.SemiBold;
                heading.Margin = new Thickness(2, 13, 0, 6);
                parent.Children.Add(heading);
                var panel = new StackPanel();
                parent.Children.Add(new Border { Background = PanelFill, CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 8, 14, 8), Child = panel });
                return panel;
            }
            private static void Split(StackPanel parent, FrameworkElement left, FrameworkElement right)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                DockPanel.SetDock(right, Dock.Right);
                row.Children.Add(right);
                row.Children.Add(left);
                parent.Children.Add(row);
            }
            private void LaunchSection(StackPanel body, int current)
            {
                var panel = Section(body, "启动方式");
                var row = new Grid();
                panel.Children.Add(row);
                var help = Label("", 12, Muted);
                help.Name = "LaunchHint";
                help.TextWrapping = TextWrapping.Wrap;
                help.LineHeight = 18;
                help.MinHeight = 36;
                help.Margin = new Thickness(2, 6, 2, 0);
                panel.Children.Add(help);

                var frame = new FrameworkElementFactory(typeof(Border));
                frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
                frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
                frame.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
                frame.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(BorderBrushProperty));
                var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
                presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
                presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
                frame.AppendChild(presenter);
                var style = new Style(typeof(RadioButton));
                style.Setters.Add(new Setter(TemplateProperty, new ControlTemplate(typeof(RadioButton)) { VisualTree = frame }));
                style.Setters.Add(new Setter(BackgroundProperty, FieldFill));
                style.Setters.Add(new Setter(ForegroundProperty, Ink));
                style.Setters.Add(new Setter(BorderBrushProperty, Line));
                var selected = new Trigger { Property = RadioButton.IsCheckedProperty, Value = true };
                selected.Setters.Add(new Setter(BackgroundProperty, Mint));
                selected.Setters.Add(new Setter(ForegroundProperty, Navy));
                selected.Setters.Add(new Setter(FontWeightProperty, FontWeights.SemiBold));
                style.Triggers.Add(selected);
                foreach (var property in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty })
                {
                    var highlight = new Trigger { Property = property, Value = true };
                    highlight.Setters.Add(new Setter(BorderBrushProperty, Ink));
                    style.Triggers.Add(highlight);
                }

                string[] labels = { "仅手动打开", "登录时在托盘待命", "随 Skydive 启动" };
                string[] hints = {
                    "登录后不自动运行。需要时双击「圈这里.exe」打开画笔。",
                    "登录后画笔常驻系统托盘。不开 Skydive 也能直接用绘画快捷键。",
                    "登录后等候 Skydive 启动，不占用绘画热键组合。\n也可长按 Ctrl 或点托盘图标提前打开画笔。"
                };
                for (int i = 0; i < launch.Length; ++i)
                {
                    int mode = i;
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(i == 0 ? 3 : 4, GridUnitType.Star) });
                    var button = new RadioButton {
                        Name = "LaunchMode" + i, Style = style, Content = labels[i], ToolTip = hints[i],
                        FontSize = 13, Cursor = Cursors.Hand, MinHeight = 33,
                        Margin = new Thickness(i == 0 ? 0 : 5, 1, 0, 0)
                    };
                    AutomationProperties.SetHelpText(button, hints[i]);
                    button.Checked += delegate { help.Text = hints[mode]; };
                    Grid.SetColumn(button, i);
                    row.Children.Add(button);
                    launch[i] = button;
                }
                // Resetting hotkeys and gestures must not change the launch preference.
                launch[current >= 0 && current < launch.Length ? current : 0].IsChecked = true;
            }
            private static void Interval(StackPanel panel, CheckBox enable, TextBox field,
                                         string action, string detail)
            {
                Configure(enable, action);
                var entry = Field(field, action + "（秒）", 75);
                var unit = Label("秒", 13, Muted);
                unit.Margin = new Thickness(7, 0, 0, 0);
                var units = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                units.Children.Add(entry);
                units.Children.Add(unit);
                var text = new StackPanel();
                text.Children.Add(enable);
                var help = Label(detail, 12, Muted);
                help.TextWrapping = TextWrapping.Wrap;
                help.Margin = new Thickness(18, 3, 4, 0);
                text.Children.Add(help);
                Split(panel, text, units);
                enable.Checked += delegate { field.IsEnabled = true; entry.Opacity = 1; };
                enable.Unchecked += delegate { field.IsEnabled = false; entry.Opacity = .43; };
            }

            internal Editor(InkOptions current, Func<InkOptions, string> apply)
            {
                this.apply = apply;
                Title = "圈这里 · 画笔设置";
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                AllowsTransparency = true;
                Background = Brushes.Transparent;
                Topmost = true;
                Width = Math.Min(490, SystemParameters.WorkArea.Width - 18);
                MaxHeight = SystemParameters.WorkArea.Height - 24;
                SizeToContent = SizeToContent.Height;
                FontFamily = new FontFamily("Microsoft YaHei UI");
                FontSize = 13.5;
                Foreground = Ink;
                UseLayoutRounding = true;
                TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
                var inner = new DockPanel();
                Content = new Border { Child = inner, BorderBrush = Line, BorderThickness = new Thickness(1),
                    Background = Navy, Padding = new Thickness(20, 14, 20, 16), CornerRadius = new CornerRadius(17) };

                var header = new DockPanel { Background = Brushes.Transparent };
                var close = ActionButton("CloseOptions", "×", 34, PanelFill, Ink);
                close.FontSize = 20;
                close.ToolTip = "关闭设置";
                close.Click += delegate { Close(); };
                DockPanel.SetDock(close, Dock.Right);
                header.Children.Add(close);
                var title = Label("画笔设置", 19, Ink);
                title.FontWeight = FontWeights.SemiBold;
                header.Children.Add(title);
                header.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                    if (e.ButtonState == MouseButtonState.Pressed) DragMove();
                };
                DockPanel.SetDock(header, Dock.Top);
                inner.Children.Add(header);

                var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
                message.Name = "OptionsStatus";
                message.TextWrapping = TextWrapping.Wrap;
                message.MaxHeight = 58;
                message.Visibility = Visibility.Collapsed;
                message.Margin = new Thickness(0, 0, 0, 7);
                footer.Children.Add(message);
                var reset = ActionButton("Defaults", "恢复默认", 92, PanelFill, Muted);
                reset.ToolTip = "恢复按键和手势的默认值，保留启动方式";
                reset.Click += delegate { Fill(new InkOptions()); };
                var cancel = ActionButton("CancelOptions", "取消", 78, Line, Ink);
                cancel.Click += delegate { Close(); };
                save = ActionButton("SaveOptions", "保存设置", 108, Mint, Navy);
                save.Margin = new Thickness(8, 0, 0, 0);
                save.Click += delegate { Submit(); };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal };
                buttons.Children.Add(cancel);
                buttons.Children.Add(save);
                reset.HorizontalAlignment = HorizontalAlignment.Left;
                Split(footer, reset, buttons);
                DockPanel.SetDock(footer, Dock.Bottom);
                inner.Children.Add(footer);
                var body = new StackPanel();
                inner.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
                LaunchSection(body, current.LaunchMode);
                var delays = Section(body, "手势与计时");
                Interval(delays, toggleOn, toggle, "单独长按 Ctrl，切换日常画笔", "0.3–3 秒。可移动鼠标，组合键照常使用。");
                Interval(delays, fixOn, fix, "画完或放置文字时，按住左键固定", "0.5–10 秒。停稳变黄后松手，不会自动清除。");
                Interval(delays, holdOn, hold, "在起点按住左键，打开图形圆盘", "0.3–3 秒。取消勾选可关闭对应手势。");
                var controls = Section(body, "绘画鼠标操作（两种模式通用）");
                Configure(swap, "互换按键");
                swap.Checked += delegate { UpdateMapping(); };
                swap.Unchecked += delegate { UpdateMapping(); };
                mapping.FontWeight = FontWeights.SemiBold;
                Split(controls, mapping, swap);
                var mouseHelp = Label("写字时右键取消草稿，中键清空全部。选图形时右键取消。", 12, Muted);
                mouseHelp.TextWrapping = TextWrapping.Wrap;
                controls.Children.Add(mouseHelp);
                var shortcuts = Section(body, "全局快捷键");
                var intro = Label("快捷键无需长按。点框录入 Ctrl、Alt 或 Shift 加字母、数字或 F1–F12。", 12, Muted);
                intro.TextWrapping = TextWrapping.Wrap;
                intro.Margin = new Thickness(0, 1, 0, 5);
                shortcuts.Children.Add(intro);
                for (int i = 0; i < bindings.Length; ++i)
                {
                    var box = new TextBox { Name = "Shortcut" + i, IsReadOnly = true, Cursor = Cursors.Hand };
                    bindings[i] = box;
                    box.PreviewKeyDown += Record;
                    Split(shortcuts, Label(Names[i], 13.5, Ink), Field(box, Names[i], 190));
                }
                PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                    if (e.Key == Key.Escape) { e.Handled = true; Close(); }
                    else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
                    { e.Handled = true; if (!e.IsRepeat) Submit(); }
                };
                Fill(current);
            }

            private void UpdateMapping()
            {
                mapping.Text = swap.IsChecked == true ? "右键清空    ·    中键退出" : "中键清空    ·    右键退出";
            }
            private void Status(string error)
            {
                message.Text = error ?? "";
                message.Visibility = String.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
            }
            private static void FillTime(CheckBox enable, TextBox field, int ms, int defaultMs)
            {
                enable.IsChecked = ms > 0;
                field.IsEnabled = ms > 0;
                ((Border)field.Parent).Opacity = field.IsEnabled ? 1 : .43;
                field.Text = Seconds(ms == 0 ? defaultMs : ms);
            }
            private void Fill(InkOptions settings)
            {
                FillTime(toggleOn, toggle, settings.ToggleMs, 600);
                FillTime(fixOn, fix, settings.FixMs, 2000);
                FillTime(holdOn, hold, settings.HoldMs, 600);
                swap.IsChecked = settings.SwapButtons;
                UpdateMapping();
                for (int i = 0; i < bindings.Length; ++i) bindings[i].Text = settings.Keys[i] ?? "";
                Status(null);
            }
            private static string Seconds(int ms) { return (ms / 1000m).ToString("0.###", CultureInfo.InvariantCulture); }
            private static bool ReadTime(CheckBox enable, TextBox field, int min, int max, out int ms)
            {
                ms = 0;
                if (enable.IsChecked != true) return true;
                decimal seconds;
                if (!Decimal.TryParse(field.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                                     CultureInfo.InvariantCulture, out seconds) || seconds > 10m) return false;
                decimal value = seconds * 1000m;
                if (value != Decimal.Truncate(value) || !ValidMs((int)value, min, max)) return false;
                ms = (int)value;
                return true;
            }
            private string GetBindings(out string[] keys)
            {
                return Normalize(Array.ConvertAll(bindings, delegate(TextBox box) { return box.Text; }), out keys);
            }
            private void Record(object sender, KeyEventArgs e)
            {
                Key key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Tab || key == Key.Escape) return;
                e.Handled = true;
                if (e.IsRepeat || key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt ||
                    key == Key.RightAlt || key == Key.LeftShift || key == Key.RightShift) return;
                uint mods = (uint)Keyboard.Modifiers;
                uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
                if (mods == 0 || (mods & ~7u) != 0 ||
                    !((vk >= 0x41 && vk <= 0x5A) || (vk >= 0x30 && vk <= 0x39) || (vk >= 0x70 && vk <= 0x7B)))
                {
                    Status("请按住 Ctrl、Alt 或 Shift，再按字母、主键盘数字或 F1–F12。");
                    return;
                }
                var box = (TextBox)sender;
                box.Text = Format(mods, vk);
                box.SelectAll();
                string[] keys;
                Status(GetBindings(out keys));
            }
            private void Submit()
            {
                if (!save.IsEnabled) return;
                var value = new InkOptions { SwapButtons = swap.IsChecked == true };
                value.LaunchMode = Array.FindIndex(launch, button => button.IsChecked == true);
                if (value.LaunchMode < 0) { Status("请选择一种启动方式。"); return; }
                if (!ReadTime(toggleOn, toggle, 300, 3000, out value.ToggleMs))
                { Status("长按 Ctrl 的时间应为 0.3–3 秒，最多保留三位小数。"); toggle.Focus(); return; }
                if (!ReadTime(fixOn, fix, 500, 10000, out value.FixMs))
                { Status("固定笔迹或文字的时间应为 0.5–10 秒，最多保留三位小数。"); fix.Focus(); return; }
                if (!ReadTime(holdOn, hold, 300, 3000, out value.HoldMs))
                { Status("打开图形圆盘的时间应为 0.3–3 秒，最多保留三位小数。"); hold.Focus(); return; }
                string error = GetBindings(out value.Keys);
                if (error != null) { Status(error); return; }
                save.IsEnabled = false;
                try { error = apply(value); }
                catch (Exception ex) { error = ex.GetBaseException().Message; }
                finally { save.IsEnabled = true; }
                if (error == null) Close();
                else Status(String.IsNullOrWhiteSpace(error) ? "设置未保存，请检查快捷键是否可用。" : error);
            }
        }
    }
}
