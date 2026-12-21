using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace HereInk
{
    // No global hotkeys, native input or user settings. Exercise the form in
    // memory, and test persistence only against our own temporary file.
    internal static class OptionsTest
    {
        private static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException(detail);
        }

        private static void Storage()
        {
            string path = Path.Combine(Path.GetTempPath(), "HereInk-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var value = InkOptions.ReadFile(path);
                Check(value.FixMs == 2000 && value.HoldMs == 600 && value.ToggleMs == 600 && !value.SwapButtons &&
                    String.Join(",", value.Keys) == "Ctrl+Alt+Q,Ctrl+Alt+J,Ctrl+Alt+D,Ctrl+Alt+P,Ctrl+Alt+N", "defaults");
                value.WriteFile(path);
                value.FixMs = 0;
                value.HoldMs = 300;
                value.ToggleMs = 925;
                value.LaunchMode = 2;
                value.SwapButtons = true;
                value.Keys[2] = "Shift+ctrl+f12";
                value.WriteFile(path);
                var actual = InkOptions.ReadFile(path);
                Check(actual.FixMs == 0 && actual.HoldMs == 300 && actual.ToggleMs == 925 && actual.SwapButtons &&
                    actual.Keys[2] == "Ctrl+Shift+F12", "atomic replacement and normalization");
                Check(Array.IndexOf(File.ReadAllLines(path), "toggleMs=925") >= 0, "Ctrl hold storage key");
                Check(actual.LaunchMode == 0 && File.ReadAllText(path).IndexOf("launch", StringComparison.OrdinalIgnoreCase) < 0,
                    "startup state is not persisted in shortcut settings");
                value.Keys[4] = "CTRL+shift+F12";
                bool rejected = false;
                try { value.WriteFile(path); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected && InkOptions.ReadFile(path).Keys[4] == "Ctrl+Alt+N", "reject duplicate before overwrite");
                File.WriteAllText(path, "fixMs=499\nholdMs=3001\ntoggleMs=299\nswap=1\ndraw=Alt+Ctrl+D\nunknown=1\n");
                actual = InkOptions.ReadFile(path);
                Check(actual.FixMs == 2000 && actual.HoldMs == 600 && actual.ToggleMs == 600 && actual.SwapButtons &&
                    actual.Keys[0] == "Ctrl+Alt+Q", "invalid values and duplicate shortcut fallback");
                string legacy = "fixMs=1789\nholdMs=0\nswap=1\ndraw=Alt+M\nclear=Ctrl+7\ndual=Shift+F1\npin=Alt+F3\nshapes=Ctrl+Y\n";
                File.WriteAllText(path, legacy);
                actual = InkOptions.ReadFile(path);
                Check(actual.ToggleMs == 600 && actual.FixMs == 1789 && actual.HoldMs == 0 && actual.SwapButtons &&
                    String.Join(",", actual.Keys) == "Alt+M,Ctrl+7,Shift+F1,Alt+F3,Ctrl+Y" &&
                    File.ReadAllText(path) == legacy, "legacy settings preserved without rewriting");
                foreach (int delay in new[] { 300, 3000, 0 })
                {
                    actual.ToggleMs = delay;
                    actual.WriteFile(path);
                    actual = InkOptions.ReadFile(path);
                    Check(actual.ToggleMs == delay && actual.Keys[0] == "Alt+M" && actual.HoldMs == 0 &&
                        actual.FixMs == 1789 && actual.SwapButtons, "Ctrl hold round trip " + delay);
                }
                actual.ToggleMs = 3001;
                rejected = false;
                try { actual.WriteFile(path); }
                catch (ArgumentOutOfRangeException) { rejected = true; }
                Check(rejected && InkOptions.ReadFile(path).ToggleMs == 0, "invalid hold duration cannot overwrite");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        private static T Find<T>(Window w, string name) where T : FrameworkElement
        {
            var node = LogicalTreeHelper.FindLogicalNode(w, name) as T;
            Check(node != null, "missing " + name);
            return node;
        }
        private static void Click(Window w, string name)
        {
            Find<Button>(w, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        private static void LaunchModes()
        {
            string[] hints = { "双击", "系统托盘", "不占用绘画热键" };
            for (int i = 0; i < 3; i++)
            {
                var current = new InkOptions { LaunchMode = i };
                InkOptions saved = null;
                var w = InkOptions.CreateWindow(current, delegate(InkOptions draft) { saved = draft; return null; });
                var hint = Find<TextBlock>(w, "LaunchHint");
                Check(Find<RadioButton>(w, "LaunchMode" + i).IsChecked == true && hint.Text.Contains(hints[i]),
                    "initial startup mode and hint " + i);
                int next = (i + 1) % 3;
                Find<RadioButton>(w, "LaunchMode" + next).IsChecked = true;
                Click(w, "Defaults");
                for (int j = 0; j < 3; j++)
                    Check(Find<RadioButton>(w, "LaunchMode" + j).IsChecked == (j == next),
                        "startup choices remain exclusive after reset");
                Check(hint.Text.Contains(hints[next]) && current.LaunchMode == i && saved == null,
                    "startup preview does not apply changes");
                Click(w, "SaveOptions");
                Check(saved != null && saved.LaunchMode == next && current.LaunchMode == i, "save launch choice " + next);
            }
            var original = new InkOptions { LaunchMode = 1 };
            bool applied = false;
            var cancel = InkOptions.CreateWindow(original, delegate { applied = true; return null; });
            Find<RadioButton>(cancel, "LaunchMode2").IsChecked = true;
            Click(cancel, "CancelOptions");
            Check(!applied && original.LaunchMode == 1, "cancel preserves the original startup choice");
        }
        private static void Editor()
        {
            var current = new InkOptions { FixMs = 0, HoldMs = 3000, ToggleMs = 0, SwapButtons = true };
            bool closed = false;
            InkOptions saved = null;
            int calls = 0;
            var w = InkOptions.CreateWindow(current, delegate(InkOptions value) {
                if (++calls == 1) return "快捷键已被占用";
                saved = value;
                return null;
            });
            w.Closed += delegate { closed = true; };
            var fix = Find<TextBox>(w, "FixDelay");
            var hold = Find<TextBox>(w, "HoldDelay");
            var toggle = Find<TextBox>(w, "ToggleDelay");
            var toggleOn = Find<CheckBox>(w, "ToggleOn");
            var status = Find<TextBlock>(w, "OptionsStatus");
            Check(!fix.IsEnabled && hold.Text == "3" && !toggle.IsEnabled && toggleOn.IsChecked == false, "open disabled");
            Click(w, "Defaults");
            Check(fix.IsEnabled && fix.Text == "2" && hold.Text == "0.6" &&
                toggleOn.IsChecked == true && toggle.IsEnabled && toggle.Text == "0.6" && current.ToggleMs == 0 &&
                Find<CheckBox>(w, "Swap").IsChecked == false && current.FixMs == 0, "reset edits draft only");
            foreach (string invalid in new[] { "0.299", "3.001", "1.0005" })
            {
                toggle.Text = invalid;
                Click(w, "SaveOptions");
                Check(calls == 0 && !closed && status.Text.Contains("Ctrl"), "Ctrl hold range " + invalid);
            }
            toggle.Text = "0.875";
            fix.Text = "10.001";
            Click(w, "SaveOptions");
            Check(calls == 0 && status.Visibility == Visibility.Visible && !closed, "range validation");
            fix.Text = "0.521";
            hold.Text = "0.299";
            Click(w, "SaveOptions");
            Check(calls == 0 && status.Text.Contains("圆盘"), "hold range validation");
            Find<CheckBox>(w, "HoldOn").IsChecked = false;
            Find<TextBox>(w, "Shortcut0").Text = "Alt+Ctrl+J";
            Click(w, "SaveOptions");
            Check(calls == 0 && status.Text.Contains("全部清除"), "conflict validation");
            Find<TextBox>(w, "Shortcut1").Text = "Ctrl+Alt+Q";
            Click(w, "SaveOptions");
            Check(!closed && calls == 1 && status.Text == "快捷键已被占用", "registration error stays open");
            Click(w, "SaveOptions");
            Check(closed && calls == 2 && saved != null && saved.FixMs == 521 && saved.HoldMs == 0 && saved.ToggleMs == 875 &&
                saved.Keys[0] == "Ctrl+Alt+J" && saved.Keys[1] == "Ctrl+Alt+Q" && !saved.SwapButtons &&
                current.Keys[0] == "Ctrl+Alt+Q" && current.SwapButtons, "swapped shortcuts and independent draft");
            InkOptions disabled = null;
            var reopened = InkOptions.CreateWindow(saved, delegate(InkOptions value) { disabled = value; return null; });
            Check(Find<TextBox>(reopened, "ToggleDelay").Text == "0.875", "reopen Ctrl hold delay");
            Find<CheckBox>(reopened, "ToggleOn").IsChecked = false;
            Check(!Find<TextBox>(reopened, "ToggleDelay").IsEnabled, "disable Ctrl hold field");
            Click(reopened, "SaveOptions");
            Check(disabled != null && disabled.ToggleMs == 0 && disabled.Keys[0] == "Ctrl+Alt+J" &&
                saved.ToggleMs == 875, "disable Ctrl hold independently of custom shortcut");
        }

        [STAThread]
        public static int Main()
        {
            uint mods, vk;
            Check(InkOptions.Parse(" Alt + CTRL + Shift + f12 ", out mods, out vk) && mods == 7 && vk == 0x7B, "F12");
            Check(InkOptions.Parse("Ctrl+0", out mods, out vk) && mods == 2 && vk == 0x30, "digit");
            foreach (var invalid in new[] { null, "X", "Ctrl", "Ctrl++Q", "Win+J", "Shift+F0", "Alt+F13", "Ctrl+CTRL+J" })
                Check(!InkOptions.Parse(invalid, out mods, out vk), "invalid " + invalid);
            Storage();
            LaunchModes();
            Editor();
            Console.WriteLine("PASS OptionsTest: launch choices, parser, legacy settings, Ctrl hold, defaults, validation, key swap and retry.");
            return 0;
        }
    }
}
