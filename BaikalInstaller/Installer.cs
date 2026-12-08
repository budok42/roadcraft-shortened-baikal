using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Байкал 65-206 для RoadCraft")]
[assembly: AssemblyProduct("Baikal 65-206 for RoadCraft")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // The same installer entry points are used by the local smoke test.
        if (args.Length == 2 && (args[0] == "--check" || args[0] == "--install" || args[0] == "--install-unverified"))
        {
            try
            {
                if (args[0] == "--check")
                    Installer.Inspect(args[1]);
                else
                    Console.WriteLine(Installer.Install(args[1], Console.WriteLine, version =>
                    {
                        string warning = Installer.VersionWarning(version);
                        if (args[0] != "--install-unverified")
                            throw new InvalidOperationException(warning);
                        Console.WriteLine(warning);
                        return true;
                    }));
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool elevatedInstall = args.Length == 2 && args[0] == "--elevated-install";
        Application.Run(new InstallerWindow(elevatedInstall ? args[1] : Installer.FindGame(),
                                            elevatedInstall && IsAdministrator()));
        return 0;
    }

    internal static bool IsAdministrator()
    {
        using (var identity = WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

internal sealed class InstallerWindow : Form
{
    private readonly TextBox gamePath = new TextBox
    {
        Dock = DockStyle.Fill, Multiline = true, WordWrap = true, ScrollBars = ScrollBars.Vertical
    };
    private readonly Button browse = new Button { Text = "Обзор…", AutoSize = true, Anchor = AnchorStyles.Top };
    private readonly Button install = new Button { Text = "Установить мод", AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly Label status = new Label { Dock = DockStyle.Fill };
    private readonly ProgressBar progress = new ProgressBar { Dock = DockStyle.Fill, Visible = false };
    private readonly int layoutDpi;
    private bool busy;

    internal InstallerWindow(string path, bool autoInstall)
    {
        SuspendLayout();
        Text = "Байкал 65-206";
        Font = new Font("Segoe UI", 10);
        // Native controls already measure the system font at the active DPI.
        // Scale the form and fixed spacing once, before arranging the controls.
        AutoScaleMode = AutoScaleMode.None;
        using (var display = Graphics.FromHwnd(IntPtr.Zero))
            layoutDpi = (int)Math.Round(display.DpiX);
        StartPosition = FormStartPosition.CenterScreen;
        Rectangle workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size frame = SizeFromClientSize(Size.Empty);
        int width = Math.Max(1, workArea.Width - frame.Width - Pixels(16));
        int height = Math.Max(1, workArea.Height - frame.Height - Pixels(16));
        ClientSize = new Size(Math.Min(Pixels(620), width), Math.Min(Pixels(255), height));
        MinimumSize = SizeFromClientSize(new Size(Math.Min(Pixels(480), width), Math.Min(Pixels(232), height)));
        gamePath.Text = path;
        gamePath.AccessibleName = "Папка RoadCraft";
        progress.AccessibleName = "Ход установки";
        status.Text = "Закройте игру перед установкой.";
        status.Padding = new Padding(0, Pixels(4), 0, 0);
        browse.Padding = install.Padding = new Padding(Pixels(6), 0, Pixels(6), 0);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 2, RowCount = 6, Dock = DockStyle.Fill, Padding = new Padding(Pixels(16)),
            GrowStyle = TableLayoutPanelGrowStyle.FixedSize
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Pixels(50)));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Pixels(24)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var version = new Label
        {
            Text = "RoadCraft для Steam · проверено на патче 806124", AutoSize = true,
            Margin = new Padding(3, 0, 3, Pixels(10))
        };
        var label = new Label { Text = "Папка RoadCraft", AutoSize = true };
        layout.Controls.Add(version, 0, 0);
        layout.Controls.Add(label, 0, 1);
        layout.Controls.Add(gamePath, 0, 2);
        layout.Controls.Add(browse, 1, 2);
        layout.Controls.Add(progress, 0, 3);
        layout.Controls.Add(status, 0, 4);
        layout.Controls.Add(install, 0, 5);
        foreach (Control row in new Control[] { version, label, progress, status, install })
            layout.SetColumnSpan(row, 2);
        Controls.Add(layout);
        AcceptButton = install;
        ActiveControl = install;

        browse.Click += delegate
        {
            using (var picker = new FolderBrowserDialog
            {
                Description = "Выберите папку RoadCraft в Steam",
                SelectedPath = gamePath.Text,
                ShowNewFolderButton = false
            })
                if (picker.ShowDialog(this) == DialogResult.OK)
                    gamePath.Text = picker.SelectedPath;
        };
        install.Click += async delegate { await RunInstall(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e) { e.Cancel = busy; };
        if (autoInstall)
            Shown += async delegate { await RunInstall(); };
        ResumeLayout(true);
    }

    private int Pixels(int logical)
    {
        return (logical * layoutDpi + 48) / 96;
    }

    private async Task RunInstall()
    {
        busy = true;
        gamePath.Enabled = browse.Enabled = install.Enabled = false;
        progress.Style = ProgressBarStyle.Marquee;
        progress.Visible = true;
        status.Text = "Проверка версии и файлов игры…";
        try
        {
            string path = gamePath.Text.Trim();
            var updates = new Progress<string>(message => status.Text = message);
            status.Text = await Task.Run(() => Installer.Install(path, ((IProgress<string>)updates).Report,
                ConfirmGameVersion));
        }
        catch (UnauthorizedAccessException error)
        {
            if (Program.IsAdministrator())
            {
                status.Text = "Windows ограничивает доступ к файлам игры.";
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            status.Text = "Для доступа к папке игры нужны права администратора.";
            var answer = MessageBox.Show(this, "Windows ограничивает запись в папку RoadCraft. Открыть установщик с правами администратора?",
                                         Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer == DialogResult.Yes)
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = Application.ExecutablePath,
                        Arguments = "--elevated-install \"" + Path.GetFullPath(gamePath.Text.Trim()).TrimEnd('\\', '/') + "\"",
                        UseShellExecute = true,
                        Verb = "runas"
                    });
                    busy = false;
                    Close();
                }
                catch (Win32Exception launchError)
                {
                    status.Text = launchError.NativeErrorCode == 1223 ? "Запрос Windows отменён." : launchError.Message;
                }
            }
        }
        catch (Exception error)
        {
            status.Text = "Установку завершить не удалось.";
            MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (!IsDisposed)
            {
                progress.Visible = false;
                gamePath.Enabled = browse.Enabled = install.Enabled = true;
            }
            busy = false;
        }
    }

    private bool ConfirmGameVersion(string version)
    {
        return (bool)Invoke(new Func<bool>(() => MessageBox.Show(this,
            Installer.VersionWarning(version) + "\n\nПродолжить установку?",
            "Другая версия RoadCraft", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes));
    }
}

internal static class Installer
{
    private const string TestedGameVersion = "8.2.PATCH.806124 Art: 806285";
    private const string Archives = @"root\paks\client\default";
    private const string Retail = @"root\bin\pc\Roadcraft - Retail.exe";
    private static readonly string[] GameProcesses = { "Roadcraft", "Roadcraft - Retail", "Roadcraft ModEditor" };

    private sealed class Asset
    {
        internal string Archive, Entry, Original, Patched;
        internal int Method;
    }

    private sealed class Package
    {
        internal string Name, Before, After;
        internal List<Asset> Changes = new List<Asset>();
        internal bool Replaced, CacheMoved;
    }

    internal static string FindGame()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        foreach (var key in new[] { @"SOFTWARE\Valve\Steam", @"SOFTWARE\WOW6432Node\Valve\Steam" })
        {
            using (var steam = hive.OpenSubKey(key))
            {
                if (steam == null)
                    continue;
                foreach (var name in new[] { "SteamPath", "InstallPath" })
                {
                    string path = steam.GetValue(name) as string;
                    if (!String.IsNullOrWhiteSpace(path))
                        roots.Add(path);
                }
            }
        }
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));

        foreach (string steamRoot in roots.ToArray())
        {
            string libraries = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            try
            {
                if (!File.Exists(libraries))
                    continue;
                foreach (Match m in Regex.Matches(File.ReadAllText(libraries), @"""path""\s+""([^""]+)"""))
                    roots.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        string fallback = "";
        foreach (string library in roots)
        {
            string apps = Path.Combine(library, "steamapps");
            string state = Path.Combine(apps, "appmanifest_2104890.acf");
            string folder = "RoadCraft";
            try
            {
                if (File.Exists(state))
                {
                    Match m = Regex.Match(File.ReadAllText(state), @"""installdir""\s+""([^""]+)""");
                    if (m.Success)
                        folder = m.Groups[1].Value;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            string candidate = Path.GetFullPath(Path.Combine(apps, "common", folder));
            if (!File.Exists(Path.Combine(candidate, Retail)))
                continue;
            if (FileVersionInfo.GetVersionInfo(Path.Combine(candidate, Retail)).FileVersion == TestedGameVersion)
                return candidate;
            fallback = candidate;
        }
        return fallback;
    }

    internal static void Inspect(string path)
    {
        string version;
        ReadPlan(ValidateGame(path, out version));
    }

    internal static string VersionWarning(string version)
    {
        return "Версия игры: " + version + ".\nПроверенная версия: " + TestedGameVersion +
            ".\n\nРесурсы «Байкала» совпадают. На этой версии установка и работа мода не гарантируются.";
    }

    private static string ValidateGame(string path, out string version)
    {
        if (String.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Выберите папку установленной игры RoadCraft.");
        string root = Path.GetFullPath(path);
        string game = Path.Combine(root, Retail);
        if (!File.Exists(game))
            throw new InvalidOperationException("В выбранной папке не найден RoadCraft для Steam.");
        version = FileVersionInfo.GetVersionInfo(game).FileVersion;
        if (String.IsNullOrWhiteSpace(version))
            version = "не определена";
        string common = Path.GetDirectoryName(root.TrimEnd('\\', '/'));
        if (common != null && String.Equals(Path.GetFileName(common), "common", StringComparison.OrdinalIgnoreCase))
        {
            string state = Path.Combine(Path.GetDirectoryName(common), "appmanifest_2104890.acf");
            if (File.Exists(state) && !Regex.IsMatch(File.ReadAllText(state), @"""StateFlags""\s+""4"""))
                throw new InvalidOperationException("Steam ещё не завершил обновление RoadCraft.");
        }
        return root;
    }

    private static void CheckGameClosed()
    {
        foreach (string name in GameProcesses)
        {
            Process[] processes = Process.GetProcessesByName(name);
            foreach (Process process in processes)
                process.Dispose();
            if (processes.Length != 0)
                throw new InvalidOperationException("Закройте RoadCraft и редактор модов перед установкой.");
        }
    }

    private static Stream Resource(string name)
    {
        return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
    }

    private static List<Package> ReadPlan(string root)
    {
        List<Asset> assets;
        using (var reader = new StreamReader(Resource("entries.tsv"), Encoding.UTF8))
            assets = reader.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split('\t'))
                .Select(c => new Asset { Archive = c[0], Entry = c[1], Original = c[2], Patched = c[3] })
                .ToList();

        var plan = new List<Package>();
        foreach (var group in assets.GroupBy(asset => asset.Archive))
        {
            var package = new Package { Name = group.Key };
            string archivePath = Path.Combine(root, Archives, package.Name);
            if (!File.Exists(archivePath))
                throw new InvalidOperationException("Steam-архив не найден. " + package.Name);
            using (var archive = ZipFile.OpenRead(archivePath))
            {
                foreach (var asset in group)
                {
                    var entry = archive.GetEntry(asset.Entry);
                    if (entry == null)
                        throw new InvalidOperationException("В архиве отсутствует ресурс " + Path.GetFileName(asset.Entry) + ".");
                    string hash;
                    using (var input = entry.Open())
                        hash = Digest(input);
                    if (hash == asset.Patched)
                        continue;
                    if (hash != asset.Original)
                        throw new InvalidOperationException("Ресурс " + Path.GetFileName(asset.Entry) +
                            " отличается от совместимой версии. Возможно, его изменило обновление или другой мод.");
                    package.Changes.Add(asset);
                }
            }
            if (package.Changes.Count != 0)
                plan.Add(package);
        }
        return plan;
    }

    internal static string Install(string path, Action<string> report, Func<string, bool> confirmUnverified)
    {
        string version;
        string root = ValidateGame(path, out version);
        CheckGameClosed();
        if (ReadPlan(root).Count == 0)
            return "Эта версия мода уже установлена.";

        string archiveDirectory = Path.Combine(root, Archives);
        string lockPath = Path.Combine(archiveDirectory, ".baikal-install.lock");
        using (new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose))
        {
            var plan = ReadPlan(root);
            if (plan.Count == 0)
                return "Эта версия мода уже установлена.";
            if (version != TestedGameVersion && !confirmUnverified(version))
                return "Установка отменена.";
            string seven = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
                .Select(Environment.GetFolderPath)
                .Where(folder => !string.IsNullOrEmpty(folder))
                .Select(folder => Path.Combine(folder, "7-Zip", "7z.exe"))
                .FirstOrDefault(File.Exists);
            if (seven == null)
                throw new FileNotFoundException("Установите 7-Zip с сайта 7-zip.org в стандартную папку и повторите установку.");
            var sizes = plan.Select(p => new FileInfo(Path.Combine(archiveDirectory, p.Name)).Length).ToArray();
            long required = sizes.Sum() + sizes.Max() + 64 * 1024 * 1024;
            if (new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace < required)
                throw new IOException("Недостаточно места для сборки архивов. Нужно около " +
                                      Math.Ceiling(required / 1073741824.0) + " ГБ свободного места.");

            string token = Guid.NewGuid().ToString("N").Substring(0, 10);
            string work = Path.Combine(root, ".baikal-" + token);
            string backup = Path.Combine(root, "Baikal-65206-backups",
                                         DateTime.Now.ToString("yyyy-MM-dd_HHmmss") + "-" + token);
            Directory.CreateDirectory(work);
            try
            {
                using (var input = Resource("payload.zip"))
                using (var payload = new ZipArchive(input, ZipArchiveMode.Read))
                {
                    for (int i = 0; i < plan.Count; i++)
                    {
                        var package = plan[i];
                        report("Сборка и проверка " + package.Name + "…");
                        string files = Path.Combine(work, i.ToString());
                        StageArchive(seven, work, files, archiveDirectory, package, payload);
                    }
                }

                report("Сохранение резервных копий и установка…");
                string currentVersion;
                ValidateGame(root, out currentVersion);
                CheckGameClosed();
                if (currentVersion != version ||
                    !ReadPlan(root).SelectMany(p => p.Changes.Select(a => a.Entry))
                                   .SequenceEqual(plan.SelectMany(p => p.Changes.Select(a => a.Entry))))
                    throw new IOException("Содержимое игры изменилось. Запустите установку заново.");
                foreach (var package in plan)
                    if (Digest(Path.Combine(archiveDirectory, package.Name)) != package.Before)
                        throw new IOException("Steam или другая программа изменили архив. Запустите установку заново.");
                Directory.CreateDirectory(backup);
                CommitArchives(work, archiveDirectory, backup, plan);
                return "Мод установлен. Копии исходных файлов в папке Baikal-65206-backups рядом с папкой root.";
            }
            finally
            {
                try { Directory.Delete(work, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static void StageArchive(string seven, string work, string files, string folder, Package package, ZipArchive payload)
    {
        string source = Path.Combine(folder, package.Name);
        string copy = Path.Combine(work, package.Name);
        package.Before = Digest(source);
        File.Copy(source, copy);
        if (Digest(copy) != package.Before)
            throw new IOException("Исходный архив изменился во время копирования.");
        var before = ArchiveIndex(seven, work, copy);
        using (var archive = ZipFile.OpenRead(copy))
        foreach (var asset in package.Changes)
        {
            string method = before[asset.Entry];
            if (method.EndsWith("|Store", StringComparison.Ordinal))
                asset.Method = 0;
            else if (method.EndsWith("|Deflate", StringComparison.Ordinal))
                asset.Method = 8;
            else
                throw new InvalidDataException("Изменился формат ресурса " + Path.GetFileName(asset.Entry) + ".");
            string target = Path.Combine(files, asset.Entry.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            using (var original = archive.GetEntry(asset.Entry).Open())
            using (var delta = payload.GetEntry(asset.Archive + "/" + asset.Entry).Open())
            using (var destination = File.Create(target))
                ApplyDelta(original, delta, destination, asset.Original);
        }
        foreach (var group in package.Changes.GroupBy(asset => asset.Method))
        {
            string method = group.Key == 0 ? "-mx=0" : "-mm=Deflate -mx=5";
            string entries = String.Join(" ", group.Select(asset => "\"" + asset.Entry + "\""));
            Seven(seven, files, "a -tzip -bd -bb0 " + method + " \"" + copy + "\" " + entries);
        }
        Seven(seven, work, "t -tzip -bd -bb0 \"" + copy + "\"");

        var after = ArchiveIndex(seven, work, copy);
        var changed = new HashSet<string>(package.Changes.Select(asset => asset.Entry), StringComparer.Ordinal);
        if (after.Count != before.Count ||
            before.Any(pair => !after.ContainsKey(pair.Key) || (!changed.Contains(pair.Key) && after[pair.Key] != pair.Value)))
            throw new InvalidDataException("Проверка обнаружила изменение посторонних записей в " + package.Name + ".");
        using (var archive = ZipFile.OpenRead(copy))
        foreach (var asset in package.Changes)
        {
            string expectedMethod = asset.Method == 0 ? "Store" : "Deflate";
            using (var input = archive.GetEntry(asset.Entry).Open())
                if (Digest(input) != asset.Patched || !after[asset.Entry].EndsWith("|" + expectedMethod, StringComparison.Ordinal))
                    throw new InvalidDataException("Проверка подготовленного ресурса не прошла. " + Path.GetFileName(asset.Entry));
        }
        package.After = Digest(copy);
    }

    private static void ApplyDelta(Stream original, Stream encoded, Stream destination, string expected)
    {
        int kind = encoded.ReadByte();
        using (var buffer = new MemoryStream())
        {
            buffer.WriteByte(0); // Keep text assets binary when generating their Git delta.
            original.CopyTo(buffer);
            buffer.Position = 1;
            if (Digest(buffer) != expected)
                throw new InvalidDataException("Исходный ресурс изменился во время подготовки.");
            var data = buffer.ToArray();
            using (var reader = new BinaryReader(encoded))
            {
                if (kind == 'l')
                {
                    if (reader.ReadByte() != 0)
                        throw new InvalidDataException("Повреждён файл мода.");
                    encoded.CopyTo(destination);
                    return;
                }
                if (kind != 'd' || ReadDeltaSize(reader) != data.Length)
                    throw new InvalidDataException("Повреждён заголовок патча.");
                int remaining = ReadDeltaSize(reader);
                bool first = true;
                while (remaining > 0)
                {
                    int command = reader.ReadByte();
                    int start = 0;
                    int count = command;
                    byte[] bytes = data;
                    if ((command & 128) != 0)
                    {
                        for (int i = 0; i < 4; i++)
                            if ((command & (1 << i)) != 0)
                                start |= reader.ReadByte() << (8 * i);
                        count = 0;
                        for (int i = 0; i < 3; i++)
                            if ((command & (16 << i)) != 0)
                                count |= reader.ReadByte() << (8 * i);
                        if (count == 0)
                            count = 65536;
                    }
                    else
                        bytes = reader.ReadBytes(count);
                    if (count == 0 || count > remaining || start < 0 || start > bytes.Length - count ||
                        (first && bytes[start] != 0))
                        throw new InvalidDataException("Повреждена команда патча.");
                    destination.Write(bytes, start + (first ? 1 : 0), count - (first ? 1 : 0));
                    remaining -= count;
                    first = false;
                }
                if (first || encoded.ReadByte() != -1)
                    throw new InvalidDataException("Повреждён размер патча.");
            }
        }
    }

    private static int ReadDeltaSize(BinaryReader reader)
    {
        int size = 0;
        for (int shift = 0; shift <= 21; shift += 7)
        {
            int part = reader.ReadByte();
            size |= (part & 127) << shift;
            if ((part & 128) == 0)
                return size;
        }
        throw new InvalidDataException("Недопустимый размер ресурса.");
    }

    private static void CommitArchives(string work, string folder, string backup, List<Package> plan)
    {
        try
        {
            foreach (var package in plan)
            {
                string active = Path.Combine(folder, package.Name);
                string saved = Path.Combine(backup, package.Name);
                File.Replace(Path.Combine(work, package.Name), active, saved);
                package.Replaced = true;
                if (File.Exists(active + ".cache"))
                {
                    File.Move(active + ".cache", saved + ".cache");
                    package.CacheMoved = true;
                }
                if (Digest(saved) != package.Before || Digest(active) != package.After)
                    throw new IOException("Контрольная сумма после установки не совпала. " + package.Name);
            }
        }
        catch
        {
            var errors = new List<string>();
            foreach (var package in Enumerable.Reverse(plan))
            {
                string active = Path.Combine(folder, package.Name);
                string saved = Path.Combine(backup, package.Name);
                try
                {
                    // A failed Windows replace can already have created its backup.
                    if (package.Replaced || File.Exists(saved))
                    {
                        string restore = Path.Combine(work, package.Name + ".restore");
                        File.Copy(saved, restore);
                        if (File.Exists(active))
                            File.Replace(restore, active, null);
                        else
                            File.Move(restore, active);
                    }
                    if (package.CacheMoved)
                        File.Move(saved + ".cache", active + ".cache");
                }
                catch (Exception error)
                {
                    errors.Add(package.Name + ": " + error.Message);
                }
            }
            if (errors.Count != 0)
                throw new IOException("Автоматический откат прерван. Исходные файлы в " + backup + "\n" + String.Join("\n", errors));
            throw;
        }
    }

    private static Dictionary<string, string> ArchiveIndex(string seven, string work, string archive)
    {
        string output = Seven(seven, work, "l -slt -ba -sccUTF-8 \"" + archive + "\"").Replace("\r\n", "\n");
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var block in output.Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in block.Split('\n'))
            {
                int split = line.IndexOf(" = ", StringComparison.Ordinal);
                if (split > 0)
                    fields[line.Substring(0, split)] = line.Substring(split + 3);
            }
            string path;
            if (fields.TryGetValue("Path", out path))
                index.Add(path.Replace('\\', '/'), fields["Size"] + "|" + fields["CRC"] + "|" + fields["Method"]);
        }
        if (index.Count == 0)
            throw new InvalidDataException("Архив не прочитан. " + Path.GetFileName(archive));
        return index;
    }

    private static string Seven(string seven, string work, string arguments)
    {
        using (var process = Process.Start(new ProcessStartInfo
        {
            FileName = seven,
            WorkingDirectory = work,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        }))
        {
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new IOException("Ошибка проверки или записи игрового архива (7-Zip " +
                                      process.ExitCode + ").\n" + output.Trim());
            return output;
        }
    }

    private static string Digest(string path)
    {
        using (var input = File.OpenRead(path))
            return Digest(input);
    }

    private static string Digest(Stream input)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
    }
}
