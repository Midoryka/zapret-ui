using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ZapretUI.Installer;

internal static class Program
{
    public const string AppName = "Zapret UI";
    public const string AppVersion = "0.3.1";
    public const string UninstallRegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ZapretUI031";

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var isUninstall = args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)
                                     || a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
        var targetArg = args.FirstOrDefault(a => a.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))?[6..];
        Application.Run(new InstallerForm(isUninstall, targetArg));
    }
}

internal sealed class InstallerForm : Form
{
    private readonly bool _isUninstall;
    private string _installDir;

    private readonly TextBox _pathBox;
    private readonly Label _pathWarning;
    private readonly CheckBox _chkDesktop;
    private readonly CheckBox _chkStartMenu;
    private readonly CheckBox _chkLaunchAfter;
    private readonly ProgressBar _progress;
    private readonly Label _statusLabel;
    private readonly Button _actionBtn;
    private readonly Button _browseBtn;

    private static readonly Color BgDark = Color.FromArgb(7, 11, 23);
    private static readonly Color CardDark = Color.FromArgb(15, 22, 42);
    private static readonly Color BorderDark = Color.FromArgb(46, 62, 102);
    private static readonly Color TextMain = Color.FromArgb(243, 247, 255);
    private static readonly Color TextMuted = Color.FromArgb(158, 176, 209);
    private static readonly Color AccentIndigo = Color.FromArgb(124, 124, 255);
    private static readonly Color AccentCyan = Color.FromArgb(56, 189, 248);
    private static readonly Color WarnAmber = Color.FromArgb(251, 191, 36);

    public InstallerForm(bool isUninstall, string? explicitDir)
    {
        _isUninstall = isUninstall;
        _installDir = explicitDir ?? Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "ZapretUI-031");

        Text = isUninstall ? $"Удаление {Program.AppName}" : $"Установка {Program.AppName} v{Program.AppVersion}";
        ClientSize = new Size(560, 430);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = BgDark;
        ForeColor = TextMain;
        Font = new Font("Segoe UI", 9.5f);

        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }

        // Header
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 96,
            Padding = new Padding(24, 18, 24, 12),
            BackColor = Color.FromArgb(13, 18, 30)
        };
        header.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderDark);
            e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
            using var brush = new LinearGradientBrush(new Rectangle(24, 22, 46, 46), AccentCyan, AccentIndigo, 45f);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var gp = RoundedRect(new Rectangle(24, 22, 46, 46), 12);
            e.Graphics.FillPath(brush, gp);

            // Swept-wing jet airplane inside header badge (mapped into 24..70 x 22..68)
            var jet = new PointF[]
            {
                new(58.5f, 33.5f),
                new(53.0f, 36.2f),
                new(50.8f, 38.5f),
                new(37.5f, 35.0f),
                new(35.0f, 37.5f),
                new(45.2f, 43.2f),
                new(40.8f, 47.6f),
                new(36.4f, 46.9f),
                new(34.5f, 48.8f),
                new(39.8f, 51.8f),
                new(42.8f, 57.0f),
                new(44.7f, 55.1f),
                new(44.0f, 50.8f),
                new(48.4f, 46.4f),
                new(54.2f, 56.5f),
                new(56.7f, 54.0f),
                new(53.2f, 40.8f),
                new(55.5f, 38.6f)
            };
            e.Graphics.FillPolygon(Brushes.White, jet);
        };

        var titleLbl = new Label
        {
            Text = isUninstall ? $"Удаление {Program.AppName}" : $"{Program.AppName} v{Program.AppVersion}",
            Font = new Font("Segoe UI", 16f, FontStyle.Bold),
            ForeColor = TextMain,
            Location = new Point(84, 20),
            AutoSize = true
        };
        var subLbl = new Label
        {
            Text = isUninstall
                ? "Удаление файлов приложения, ярлыков и записи о программе"
                : "Современный интерфейс для zapret-discord-youtube (без изменения ядра)",
            Font = new Font("Segoe UI", 9f),
            ForeColor = TextMuted,
            Location = new Point(85, 50),
            AutoSize = true
        };
        header.Controls.Add(titleLbl);
        header.Controls.Add(subLbl);
        Controls.Add(header);

        // Card panel
        var card = new Panel
        {
            Location = new Point(24, 114),
            Size = new Size(512, 236),
            BackColor = CardDark,
            Padding = new Padding(18)
        };
        card.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderDark);
            e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };
        Controls.Add(card);

        var pathLbl = new Label
        {
            Text = isUninstall ? "Папка установленного приложения:" : "Папка установки (рекомендуется без кириллицы, например C:\\ZapretUI):",
            ForeColor = TextMuted,
            Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
            Location = new Point(18, 16),
            AutoSize = true
        };
        card.Controls.Add(pathLbl);

        _pathBox = new TextBox
        {
            Text = _installDir,
            Location = new Point(18, 40),
            Size = new Size(382, 27),
            BackColor = BgDark,
            ForeColor = TextMain,
            BorderStyle = BorderStyle.FixedSingle,
            ReadOnly = isUninstall
        };
        _pathBox.TextChanged += (_, _) => ValidatePathWarning();
        card.Controls.Add(_pathBox);

        _browseBtn = new Button
        {
            Text = "Обзор...",
            Location = new Point(408, 39),
            Size = new Size(84, 28),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(28, 36, 56),
            ForeColor = TextMain,
            Enabled = !isUninstall
        };
        _browseBtn.FlatAppearance.BorderColor = BorderDark;
        _browseBtn.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _pathBox.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                var p = dlg.SelectedPath;
                if (!p.EndsWith("ZapretUI", StringComparison.OrdinalIgnoreCase))
                    p = Path.Combine(p, "ZapretUI");
                _pathBox.Text = p;
            }
        };
        card.Controls.Add(_browseBtn);

        _pathWarning = new Label
        {
            Location = new Point(18, 72),
            Size = new Size(474, 34),
            ForeColor = WarnAmber,
            Font = new Font("Segoe UI", 8.5f),
            Visible = false
        };
        card.Controls.Add(_pathWarning);

        _chkDesktop = new CheckBox
        {
            Text = "Создать ярлык на Рабочем столе",
            Checked = true,
            ForeColor = TextMain,
            Location = new Point(18, 110),
            AutoSize = true,
            Visible = !isUninstall
        };
        _chkStartMenu = new CheckBox
        {
            Text = "Добавить в меню Пуск",
            Checked = true,
            ForeColor = TextMain,
            Location = new Point(18, 136),
            AutoSize = true,
            Visible = !isUninstall
        };
        _chkLaunchAfter = new CheckBox
        {
            Text = "Запустить Zapret Studio после установки",
            Checked = true,
            ForeColor = TextMain,
            Location = new Point(18, 162),
            AutoSize = true,
            Visible = !isUninstall
        };
        card.Controls.Add(_chkDesktop);
        card.Controls.Add(_chkStartMenu);
        card.Controls.Add(_chkLaunchAfter);

        if (isUninstall)
        {
            var uninstInfo = new Label
            {
                Text = "Будет остановлен процесс ZapretUI и удалена папка установки.\nЕсли служба Windows «zapret» была установлена, сначала удалите её внутри приложения.",
                ForeColor = TextMuted,
                Location = new Point(18, 95),
                Size = new Size(474, 56)
            };
            card.Controls.Add(uninstInfo);
        }

        _statusLabel = new Label
        {
            Text = isUninstall ? "Готово к удалению." : "Готово к установке.",
            ForeColor = TextMuted,
            Location = new Point(18, 196),
            Size = new Size(474, 20)
        };
        card.Controls.Add(_statusLabel);

        _progress = new ProgressBar
        {
            Location = new Point(24, 366),
            Size = new Size(340, 12),
            Style = ProgressBarStyle.Continuous
        };
        Controls.Add(_progress);

        _actionBtn = new Button
        {
            Text = isUninstall ? "Удалить" : "Установить",
            Location = new Point(380, 362),
            Size = new Size(156, 38),
            FlatStyle = FlatStyle.Flat,
            BackColor = AccentIndigo,
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        _actionBtn.FlatAppearance.BorderSize = 0;
        _actionBtn.Click += async (_, _) =>
        {
            if (_isUninstall) await RunUninstallAsync();
            else await RunInstallAsync();
        };
        Controls.Add(_actionBtn);

        ValidatePathWarning();
    }

    private void ValidatePathWarning()
    {
        if (_isUninstall) return;
        var p = _pathBox.Text.Trim();
        var warnings = new List<string>();
        if (Regex.IsMatch(p, @"[\u0400-\u04FF]"))
            warnings.Add("Путь содержит кириллицу — это может нарушать работу драйвера WinDivert.");
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        if (!string.IsNullOrEmpty(oneDrive) && p.StartsWith(oneDrive, StringComparison.OrdinalIgnoreCase))
            warnings.Add("Не рекомендуется устанавливать в папку OneDrive.");

        _pathWarning.Visible = warnings.Count > 0;
        _pathWarning.Text = string.Join(" ", warnings);
    }

    private async Task RunInstallAsync()
    {
        var dest = _pathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(dest))
        {
            MessageBox.Show(this, "Укажите корректную папку установки.", Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _actionBtn.Enabled = false;
        _browseBtn.Enabled = false;
        _pathBox.ReadOnly = true;

        try
        {
            _statusLabel.Text = "Остановка запущенных копий ZapretUI...";
            _progress.Value = 10;
            foreach (var p in Process.GetProcessesByName("ZapretUI"))
            {
                try { p.Kill(); await p.WaitForExitAsync(); } catch { }
                finally { p.Dispose(); }
            }

            Directory.CreateDirectory(dest);

            _statusLabel.Text = "Распаковка файлов приложения и ядра...";
            _progress.Value = 25;

            var asm = Assembly.GetExecutingAssembly();
            using var resStream = asm.GetManifestResourceStream("ZapretUI.Payload.zip")
                ?? throw new InvalidOperationException("Встроенный архив ZapretUI.Payload.zip не найден внутри установщика.");

            await Task.Run(() =>
            {
                using var zip = new ZipArchive(resStream, ZipArchiveMode.Read);
                int total = Math.Max(1, zip.Entries.Count);
                int done = 0;

                foreach (var entry in zip.Entries)
                {
                    done++;
                    if (string.IsNullOrEmpty(entry.Name)) continue;

                    var outPath = Path.GetFullPath(Path.Combine(dest, entry.FullName));
                    if (!outPath.StartsWith(Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                        continue;

                    // Preserve existing user custom files during upgrade
                    var fileName = Path.GetFileName(outPath);
                    if ((fileName.EndsWith("-user.txt", StringComparison.OrdinalIgnoreCase) ||
                         fileName.Equals("zapret-ui.config.json", StringComparison.OrdinalIgnoreCase)) &&
                        File.Exists(outPath))
                    {
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                    entry.ExtractToFile(outPath, overwrite: true);

                    if (done % 5 == 0 || done == total)
                    {
                        int pct = 25 + (int)(60.0 * done / total);
                        Invoke(() => _progress.Value = Math.Min(85, pct));
                    }
                }
            });

            // Copy self as Uninstall.exe
            var selfExe = Environment.ProcessPath;
            var uninstallerPath = Path.Combine(dest, "Uninstall.exe");
            if (!string.IsNullOrEmpty(selfExe) && File.Exists(selfExe) &&
                !string.Equals(Path.GetFullPath(selfExe), Path.GetFullPath(uninstallerPath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(selfExe, uninstallerPath, overwrite: true);
            }

            var mainExe = Path.Combine(dest, "ZapretUI.exe");
            _statusLabel.Text = "Создание ярлыков и регистрация в системе...";
            _progress.Value = 92;

            if (_chkDesktop.Checked)
            {
                var desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{Program.AppName}.lnk");
                CreateShortcut(desktopLnk, mainExe, dest, "Zapret UI — Свободный доступ");
            }

            if (_chkStartMenu.Checked)
            {
                var startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Program.AppName);
                Directory.CreateDirectory(startDir);
                CreateShortcut(Path.Combine(startDir, $"{Program.AppName}.lnk"), mainExe, dest, "Zapret Studio");
                CreateShortcut(Path.Combine(startDir, $"Удалить {Program.AppName}.lnk"), uninstallerPath, dest, "Uninstall", $"--uninstall --dir=\"{dest}\"");
            }

            RegisterUninstallEntry(dest, uninstallerPath, mainExe);

            _progress.Value = 100;
            _statusLabel.Text = "Установка успешно завершена!";

            if (_chkLaunchAfter.Checked && File.Exists(mainExe))
            {
                Process.Start(new ProcessStartInfo(mainExe) { WorkingDirectory = dest, UseShellExecute = true });
            }

            MessageBox.Show(this, $"{Program.AppName} успешно установлен в:\n{dest}", Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
        catch (Exception ex)
        {
            _actionBtn.Enabled = true;
            _browseBtn.Enabled = true;
            _pathBox.ReadOnly = false;
            _statusLabel.Text = "Ошибка установки.";
            MessageBox.Show(this, $"Ошибка установки:\n{ex.Message}", Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task RunUninstallAsync()
    {
        var dest = _pathBox.Text.Trim();
        _actionBtn.Enabled = false;
        try
        {
            _statusLabel.Text = "Остановка ZapretUI...";
            _progress.Value = 25;
            foreach (var name in new[] { "ZapretUI", "winws" })
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try { p.Kill(); await p.WaitForExitAsync(); } catch { }
                    finally { p.Dispose(); }
                }
            }

            _statusLabel.Text = "Удаление ярлыков и записи из реестра...";
            _progress.Value = 60;

            var desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{Program.AppName}.lnk");
            if (File.Exists(desktopLnk)) File.Delete(desktopLnk);

            var startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Program.AppName);
            if (Directory.Exists(startDir)) Directory.Delete(startDir, recursive: true);

            try { Registry.CurrentUser.DeleteSubKeyTree(Program.UninstallRegKey, false); } catch { }

            _progress.Value = 90;
            _statusLabel.Text = "Очистка директории...";

            // Schedule self-delete if running from inside dest
            var cmd = $"/c ping 127.0.0.1 -n 3 > nul & rd /s /q \"{dest}\"";
            Process.Start(new ProcessStartInfo("cmd.exe", cmd) { CreateNoWindow = true, UseShellExecute = false });

            _progress.Value = 100;
            MessageBox.Show(this, $"{Program.AppName} удалён.", Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
        catch (Exception ex)
        {
            _actionBtn.Enabled = true;
            MessageBox.Show(this, $"Ошибка удаления: {ex.Message}", Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void RegisterUninstallEntry(string installDir, string uninstallerPath, string iconExe)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Program.UninstallRegKey);
            key.SetValue("DisplayName", Program.AppName);
            key.SetValue("DisplayVersion", Program.AppVersion);
            key.SetValue("Publisher", "Zapret Studio Fork (Flowseal/bol-van)");
            key.SetValue("InstallLocation", installDir);
            key.SetValue("DisplayIcon", iconExe);
            key.SetValue("UninstallString", $"\"{uninstallerPath}\" --uninstall --dir=\"{installDir}\"");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        catch { }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDir, string description, string arguments = "")
    {
        var psScript = $@"
$ws = New-Object -ComObject WScript.Shell
$s = $ws.CreateShortcut('{EscapePs(shortcutPath)}')
$s.TargetPath = '{EscapePs(targetPath)}'
$s.WorkingDirectory = '{EscapePs(workingDir)}'
$s.Description = '{EscapePs(description)}'
$s.Arguments = '{EscapePs(arguments)}'
$s.IconLocation = '{EscapePs(targetPath)},0'
$s.Save()";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psScript));
        using var proc = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -EncodedCommand {encoded}")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        });
        proc?.WaitForExit(5000);
    }

    private static string EscapePs(string s) => s.Replace("'", "''");

    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
