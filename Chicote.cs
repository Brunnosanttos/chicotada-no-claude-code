// =====================================================================
//  Chicote.exe - estala um chicote na tela quando você aperta os dois
//  botões do mouse ao mesmo tempo.
//
//  Compilar: rode build.bat (usa o compilador C# que já vem no Windows,
//  não precisa instalar nada).
//
//  O programa fica no canto do relógio (bandeja do sistema). Clique com
//  o botão direito no ícone para testar, ligar/desligar o som, mudar o
//  tamanho, iniciar com o Windows ou sair.
// =====================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Media;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Chicote")]
[assembly: AssemblyProduct(ChicoteApp.AppInfo.Product)]
[assembly: AssemblyVersion(ChicoteApp.AppInfo.Version)]
[assembly: AssemblyFileVersion(ChicoteApp.AppInfo.Version)]

namespace ChicoteApp
{
    static class AppInfo
    {
        // A cada atualização: aumente aqui, compile e publique uma Release com a tag "v" + Version
        // (ex.: "1.3" -> tag v1.3) e o Chicote.exe anexado. Quem tem o Chicote recebe o aviso.
        public const string Version = "1.3.1";
        public const string Repo = "Brunnosanttos/chicotada-no-claude-code";
        public const string Product = "Chicotada no Claude Code";
    }

    // -----------------------------------------------------------------
    //  Ponto de entrada
    // -----------------------------------------------------------------
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Native.EnableDpiAwareness();

            string cmd = args.Length > 0 ? args[0] : "";
            // ferramentas de teste: a arma vem por último ("havaiana"; sem nada = chicote)
            string weapon = args.Length > 0 && args[args.Length - 1] == "havaiana" ? "havaiana" : "chicote";
            if (cmd == "--render" && args.Length > 1)
            {
                if (weapon == "havaiana") DevTools.RenderHavaiana(args[1]); else DevTools.Render(args[1]);
                return;
            }
            if (cmd == "--export-icon" && args.Length > 1) { File.WriteAllBytes(args[1], IconFactory.BuildIco()); return; }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (cmd == "--selftest" && args.Length > 1) { DevTools.SelfTest(args[1], weapon); return; }
            if (cmd == "--typetest" && args.Length > 1)
            {
                ClaudePoke.Message = ClaudePoke.Messages[weapon == "havaiana" ? 1 : 0];
                DevTools.TypeTest(args[1]);
                return;
            }
            if (cmd == "--probe" && args.Length > 3) { DevTools.Probe(int.Parse(args[1]), int.Parse(args[2]), args[3], weapon); return; }
            if (cmd == "--poke-sim" && args.Length > 2) { DevTools.PokeSim(args[1], int.Parse(args[2]), args.Length > 3 ? args[3] : ""); return; }
            if (cmd == "--update-test" && args.Length > 2) { DevTools.UpdateTest(args[1], args[2], args.Length > 3 && args[3] == "install"); return; }

            // depois de uma atualização: espera a versão antiga fechar e apaga o exe velho
            bool updated = cmd == "--updated";
            if (updated) Updater.FinishUpdate(args.Length > 1 ? args[1] : "");
            else Updater.CleanUp();

            bool isNew;
            using (Mutex mutex = new Mutex(true, "Local\\ChicoteMouse_SingleInstance", out isNew))
            {
                // já tem um Chicote aberto: se for mais velho, este fecha ele e assume
                if (!isNew && !TakeOver(mutex)) return;
                bool quiet = Array.IndexOf(args, "--autostart") >= 0;
                Application.Run(new TrayApp(quiet, updated || !isNew));
            }
        }

        static bool TakeOver(Mutex mutex)
        {
            Version mine = Updater.Current;
            RunningCopy other = Takeover.FindRunning();
            if (other == null || other.Version >= mine)
            {
                if (other != null) other.Process.Dispose();
                string msg = other != null && other.Version > mine
                    ? "Já está rodando um Chicote mais novo (" + Updater.Pretty(other.Version) + ") - procure o ícone perto do relógio."
                    : "O Chicote já está rodando - procure o ícone perto do relógio.";
                MessageBox.Show(msg, "Chicote", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            bool closed;
            using (other.Process) closed = Takeover.Close(other.Process);
            bool owned = false;
            if (closed)
            {
                try { owned = mutex.WaitOne(5000); }
                catch (AbandonedMutexException) { owned = true; } // a cópia velha fechou sem soltar: agora é nosso
            }
            if (!owned)
            {
                MessageBox.Show("Tem um Chicote mais antigo aberto e não consegui fechá-lo.\n" +
                    "Feche pelo ícone perto do relógio (botão direito → Sair) e abra este de novo.",
                    "Chicote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return owned;
        }
    }

    // -----------------------------------------------------------------
    //  Abriu uma versão nova com uma mais velha rodando: a nova fecha a
    //  velha e assume, sem ninguém precisar clicar em "Sair".
    // -----------------------------------------------------------------
    sealed class RunningCopy
    {
        public Process Process;
        public Version Version;   // 0.0 = v1.0/v1.1, que ainda não tinham número de versão no exe
    }

    static class Takeover
    {
        const string ExitEventPrefix = @"Local\ChicoteMouse_Exit_";
        static EventWaitHandle exitEvent;
        static RegisteredWaitHandle exitWait;

        // cada cópia (v1.3+) atende a um pedido para fechar direitinho (sem deixar ícone "fantasma")
        public static void ListenForExit(Action onExit)
        {
            exitEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ExitEventPrefix + Process.GetCurrentProcess().Id);
            exitWait = ThreadPool.RegisterWaitForSingleObject(exitEvent, delegate { onExit(); }, null, -1, true);
        }

        // procura outro Chicote rodando nesta sessão do Windows (mesmo se o exe tiver outro nome, ex.: "Chicote (1).exe")
        public static RunningCopy FindRunning()
        {
            Process self = Process.GetCurrentProcess();
            foreach (Process p in Process.GetProcesses())
            {
                bool keep = false;
                try
                {
                    if (p.Id == self.Id || p.SessionId != self.SessionId) continue;
                    if (p.ProcessName.IndexOf("chicote", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    FileVersionInfo info = FileVersionInfo.GetVersionInfo(p.MainModule.FileName);
                    Version v;
                    if (info.ProductName == AppInfo.Product && Version.TryParse(info.FileVersion, out v)) { }
                    else if (string.Equals(info.OriginalFilename, "Chicote.exe", StringComparison.OrdinalIgnoreCase)) v = new Version(0, 0);
                    else continue;
                    RunningCopy found = new RunningCopy();
                    found.Process = p;
                    found.Version = Updater.Normalize(v);
                    keep = true;
                    return found;
                }
                catch { }
                finally { if (!keep) p.Dispose(); }
            }
            return null;
        }

        // pede para a cópia velha fechar; se ela não souber atender (v1.2 ou mais velha), encerra o processo
        public static bool Close(Process p)
        {
            try
            {
                EventWaitHandle ev = null;
                try { ev = EventWaitHandle.OpenExisting(ExitEventPrefix + p.Id); }
                catch { } // versão antiga: não tem o sinal
                if (ev != null)
                {
                    using (ev) ev.Set();
                    if (p.WaitForExit(5000)) return true;
                }
                p.Kill();
                return p.WaitForExit(5000);
            }
            catch
            {
                try { return p.HasExited; } catch { return false; }
            }
        }
    }

    // -----------------------------------------------------------------
    //  Ícone na bandeja + menu
    // -----------------------------------------------------------------
    sealed class TrayApp : ApplicationContext
    {
        const string SettingsKey = @"Software\ChicoteMouse";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValue = "ChicoteMouse";

        readonly NotifyIcon tray;
        readonly WhipPlayer player;
        readonly ToolStripMenuItem miSound, miStartup, miPoke;
        readonly List<ToolStripMenuItem> sizeItems = new List<ToolStripMenuItem>();
        readonly List<ToolStripMenuItem> weaponItems = new List<ToolStripMenuItem>();
        readonly IStrike[] weapons;
        int weapon;

        // atualização
        readonly Control ui;                       // para voltar à thread da interface
        readonly System.Windows.Forms.Timer updateTimer;
        readonly ToolStripMenuItem miUpdateNow, miUpdateAuto;
        readonly ToolStripSeparator miUpdateSep;
        UpdateInfo pending;
        Version notified;
        bool checking, updating, balloonIsUpdate;
        const int FirstCheckMs = 20 * 1000;          // 20 s depois de abrir
        const int CheckEveryMs = 6 * 60 * 60 * 1000; // depois, a cada 6 horas

        public TrayApp(bool quiet, bool updated)
        {
            ui = new Control();
            IntPtr uiHandle = ui.Handle;           // cria a janela agora, nesta thread
            // se abrirem uma versão mais nova, ela pede para esta fechar
            Takeover.ListenForExit(delegate
            {
                try { ui.BeginInvoke(new Action(ExitThread)); } catch (InvalidOperationException) { }
            });
            weapons = new IStrike[] { WhipAnimation.Build(), HavaianaAnimation.Build() };
            weapon = ReadSetting("Arma", 0) == 1 ? 1 : 0;
            player = new WhipPlayer(weapons[weapon]);
            player.SoundEnabled = ReadSetting("Som", 1) != 0;
            player.SizeFactor = ReadSetting("Tamanho", 100) / 100f;

            ContextMenuStrip menu = new ContextMenuStrip();

            // aparece só quando sai versão nova
            miUpdateNow = new ToolStripMenuItem("Atualizar");
            miUpdateNow.Font = new Font(miUpdateNow.Font, FontStyle.Bold);
            miUpdateNow.Visible = false;
            miUpdateNow.Click += delegate { StartUpdate(); };
            menu.Items.Add(miUpdateNow);
            miUpdateSep = new ToolStripSeparator();
            miUpdateSep.Visible = false;
            menu.Items.Add(miUpdateSep);

            ToolStripMenuItem miTest = new ToolStripMenuItem("Testar agora");
            miTest.Font = new Font(miTest.Font, FontStyle.Bold);
            miTest.Click += delegate { player.TriggerAtScreenCenter(); };
            menu.Items.Add(miTest);
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miWeapon = new ToolStripMenuItem("Arma");
            AddWeapon(miWeapon, "Chicote", 0);
            AddWeapon(miWeapon, "Havaiana de pau", 1);
            menu.Items.Add(miWeapon);

            miSound = new ToolStripMenuItem("Som");
            miSound.Checked = player.SoundEnabled;
            miSound.Click += delegate
            {
                player.SoundEnabled = !player.SoundEnabled;
                miSound.Checked = player.SoundEnabled;
                WriteSetting("Som", player.SoundEnabled ? 1 : 0);
            };
            menu.Items.Add(miSound);

            ClaudePoke.Enabled = ReadSetting("Provocar", 1) != 0;
            ClaudePoke.Message = ClaudePoke.Messages[weapon];
            miPoke = new ToolStripMenuItem(PokeLabel());
            miPoke.Checked = ClaudePoke.Enabled;
            miPoke.Click += delegate
            {
                ClaudePoke.Enabled = !ClaudePoke.Enabled;
                miPoke.Checked = ClaudePoke.Enabled;
                WriteSetting("Provocar", ClaudePoke.Enabled ? 1 : 0);
            };
            menu.Items.Add(miPoke);

            ToolStripMenuItem miSize = new ToolStripMenuItem("Tamanho");
            AddSize(miSize, "Pequeno", 75);
            AddSize(miSize, "Médio", 100);
            AddSize(miSize, "Grande", 140);
            menu.Items.Add(miSize);

            miStartup = new ToolStripMenuItem("Iniciar com o Windows");
            miStartup.Checked = IsStartupEnabled();
            miStartup.Click += delegate
            {
                SetStartup(!IsStartupEnabled());
                miStartup.Checked = IsStartupEnabled();
            };
            menu.Items.Add(miStartup);

            ToolStripMenuItem miUpdate = new ToolStripMenuItem("Atualização");
            ToolStripMenuItem miVersion = new ToolStripMenuItem("Versão instalada: " + Updater.Pretty(Updater.Current));
            miVersion.Enabled = false;
            miUpdate.DropDownItems.Add(miVersion);
            ToolStripMenuItem miCheck = new ToolStripMenuItem("Procurar atualização agora");
            miCheck.Click += delegate { CheckForUpdate(true); };
            miUpdate.DropDownItems.Add(miCheck);
            miUpdateAuto = new ToolStripMenuItem("Avisar quando sair versão nova");
            miUpdateAuto.Checked = ReadSetting("AvisarAtualizacao", 1) != 0;
            miUpdateAuto.Click += delegate
            {
                miUpdateAuto.Checked = !miUpdateAuto.Checked;
                WriteSetting("AvisarAtualizacao", miUpdateAuto.Checked ? 1 : 0);
            };
            miUpdate.DropDownItems.Add(miUpdateAuto);
            menu.Items.Add(miUpdate);
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miExit = new ToolStripMenuItem("Sair");
            miExit.Click += delegate { ExitThread(); };
            menu.Items.Add(miExit);

            // se o .exe mudou de lugar, atualiza o caminho do "iniciar com o Windows"
            if (IsStartupEnabled()) SetStartup(true);

            tray = new NotifyIcon();
            tray.Icon = IconFactory.TrayIcon(weapon == 1);
            tray.Text = "Chicote " + Updater.Pretty(Updater.Current) + " - aperte os 2 botões do mouse";
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { player.TriggerAtScreenCenter(); };
            tray.BalloonTipClicked += delegate
            {
                bool wasUpdate = balloonIsUpdate;
                balloonIsUpdate = false;
                if (wasUpdate) StartUpdate();
            };
            tray.BalloonTipClosed += delegate { balloonIsUpdate = false; };
            tray.Visible = true;

            updateTimer = new System.Windows.Forms.Timer();
            updateTimer.Interval = FirstCheckMs;
            updateTimer.Tick += delegate
            {
                updateTimer.Interval = CheckEveryMs;
                if (miUpdateAuto.Checked) CheckForUpdate(false);
            };
            updateTimer.Start();

            MouseHook.BothButtonsPressed += player.TriggerAsync;
            if (!MouseHook.Install())
            {
                MessageBox.Show("Não consegui monitorar o mouse (erro " + Marshal.GetLastWin32Error() + ").",
                    "Chicote", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            if (updated)
            {
                tray.ShowBalloonTip(5000, "Chicote atualizado para " + Updater.Pretty(Updater.Current) + "!",
                    "Tudo pronto. Suas configurações continuam as mesmas.", ToolTipIcon.Info);
            }
            else if (!quiet)
            {
                tray.ShowBalloonTip(4000, weapon == 1 ? "Havaiana de pau pronta!" : "Chicote pronto!",
                    "Aperte os dois botões do mouse ao mesmo tempo.\n" +
                    "Para trocar a arma ou sair, clique com o botão direito neste ícone.", ToolTipIcon.Info);
            }
        }

        // procura versão nova numa thread separada; manual = o usuário pediu pelo menu
        void CheckForUpdate(bool manual)
        {
            if (checking || updating) return;
            checking = true;
            Thread t = new Thread(delegate()
            {
                UpdateInfo found = null;
                Exception error = null;
                try { found = Updater.Check(); }
                catch (Exception ex) { error = ex; }
                try { ui.BeginInvoke(new Action(delegate { checking = false; OnUpdateChecked(found, error, manual); })); }
                catch (InvalidOperationException) { } // o programa já fechou
            });
            t.IsBackground = true;
            t.Start();
        }

        void OnUpdateChecked(UpdateInfo found, Exception error, bool manual)
        {
            if (error != null)
            {
                if (manual)
                    MessageBox.Show("Não consegui procurar atualização:\n" + error.Message, "Chicote",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (found == null)
            {
                if (manual)
                    MessageBox.Show("Você já está com a versão mais nova (" + Updater.Pretty(Updater.Current) + ").",
                        "Chicote", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            pending = found;
            string ver = Updater.Pretty(found.Version);
            miUpdateNow.Text = "Atualizar para " + ver;
            miUpdateNow.Visible = true;
            miUpdateSep.Visible = true;
            if (manual)
            {
                if (MessageBox.Show("Saiu o Chicote " + ver + " (você está com a " + Updater.Pretty(Updater.Current) + ").\n\nAtualizar agora?",
                        "Chicote", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    StartUpdate();
            }
            else if (!found.Version.Equals(notified))
            {
                notified = found.Version;   // avisa uma vez por versão
                balloonIsUpdate = true;
                tray.ShowBalloonTip(10000, "Nova versão do Chicote: " + ver, "Clique aqui para atualizar.", ToolTipIcon.Info);
            }
        }

        void StartUpdate()
        {
            if (pending == null || updating) return;
            updating = true;
            UpdateInfo u = pending;
            string ver = Updater.Pretty(u.Version);
            miUpdateNow.Enabled = false;
            miUpdateNow.Text = "Atualizando para " + ver + "...";
            Thread t = new Thread(delegate()
            {
                string exe = null;
                Exception error = null;
                try { exe = Updater.Install(u); }
                catch (Exception ex) { error = ex; }
                ui.BeginInvoke(new Action(delegate
                {
                    if (error == null)
                    {
                        try { Updater.Relaunch(exe); ExitThread(); return; }
                        catch (Exception ex) { error = ex; }
                    }
                    updating = false;
                    miUpdateNow.Enabled = true;
                    miUpdateNow.Text = "Atualizar para " + ver;
                    if (MessageBox.Show("Não consegui atualizar sozinho:\n" + error.Message +
                            "\n\nQuer abrir a página do GitHub para baixar a versão nova?", "Chicote",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                        Updater.OpenPage(u);
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        static string PokeLabel()
        {
            return "Acertou o Claude Code: \"" + ClaudePoke.Message + "\"";
        }

        void AddWeapon(ToolStripMenuItem parent, string label, int index)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(label);
            item.Checked = index == weapon;
            item.Click += delegate
            {
                weapon = index;
                player.SetStrike(weapons[index]);
                ClaudePoke.Message = ClaudePoke.Messages[index];
                miPoke.Text = PokeLabel();
                WriteSetting("Arma", index);
                foreach (ToolStripMenuItem other in weaponItems) other.Checked = other == item;
                Icon old = tray.Icon;
                tray.Icon = IconFactory.TrayIcon(index == 1);
                if (old != null) { Native.DestroyIcon(old.Handle); old.Dispose(); }
                player.TriggerAtScreenCenter();
            };
            weaponItems.Add(item);
            parent.DropDownItems.Add(item);
        }

        void AddSize(ToolStripMenuItem parent, string label, int percent)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(label);
            item.Checked = Math.Abs(player.SizeFactor * 100f - percent) < 1f;
            item.Click += delegate
            {
                player.SizeFactor = percent / 100f;
                WriteSetting("Tamanho", percent);
                foreach (ToolStripMenuItem other in sizeItems) other.Checked = other == item;
                player.TriggerAtScreenCenter();
            };
            sizeItems.Add(item);
            parent.DropDownItems.Add(item);
        }

        static int ReadSetting(string name, int fallback)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey))
                {
                    if (k == null) return fallback;
                    object v = k.GetValue(name);
                    return v is int ? (int)v : fallback;
                }
            }
            catch { return fallback; }
        }

        static void WriteSetting(string name, int value)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey))
                    k.SetValue(name, value, RegistryValueKind.DWord);
            }
            catch { }
        }

        static string StartupCommand
        {
            get { return "\"" + Application.ExecutablePath + "\" --autostart"; }
        }

        static bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(RunValue) != null;
            }
            catch { return false; }
        }

        static void SetStartup(bool enable)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (enable) k.SetValue(RunValue, StartupCommand);
                    else k.DeleteValue(RunValue, false);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Não consegui alterar a inicialização: " + ex.Message, "Chicote");
            }
        }

        protected override void ExitThreadCore()
        {
            updateTimer.Stop();
            updateTimer.Dispose();
            MouseHook.Uninstall();
            tray.Visible = false;
            tray.Dispose();
            player.Dispose();
            // "ui" fica viva até o processo acabar: uma thread de atualização ainda pode chamar BeginInvoke nela
            base.ExitThreadCore();
        }
    }

    // -----------------------------------------------------------------
    //  Atualização automática: confere a última Release no GitHub,
    //  baixa o Chicote.exe novo, confere o SHA-256 e se troca por ele.
    // -----------------------------------------------------------------
    sealed class UpdateInfo
    {
        public Version Version;
        public string Tag, PageUrl, DownloadUrl, Sha256;
        public long Size;
    }

    static class Updater
    {
        const string ApiLatest = "https://api.github.com/repos/" + AppInfo.Repo + "/releases/latest";
        const string PageLatest = "https://github.com/" + AppInfo.Repo + "/releases/latest";
        const string AssetName = "Chicote.exe";
        public static string ApiOverride;   // só para teste (--update-test), aponta para um servidor local

        public static Version Current
        {
            get { return Normalize(typeof(Updater).Assembly.GetName().Version); }
        }

        public static string Pretty(Version v)
        {
            return "v" + (v.Build > 0 ? v.ToString(3) : v.ToString(2));
        }

        public static Version Normalize(Version v)
        {
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
        }

        static Version ParseTag(string tag)
        {
            Version v;
            string s = (tag ?? "").Trim().TrimStart('v', 'V');
            return Version.TryParse(s, out v) ? Normalize(v) : null;
        }

        static WebClient NewClient()
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2 (exigido pelo GitHub)
            WebClient wc = new WebClient();
            wc.Encoding = Encoding.UTF8;
            wc.Headers[HttpRequestHeader.UserAgent] = "Chicote-Updater/" + AppInfo.Version;
            return wc;
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) ? v as string : null;
        }

        static bool TrustedDownload(string url)
        {
            if (url == null) return false;
            if (ApiOverride != null) return url.StartsWith("http://127.0.0.1:") || url.StartsWith("http://localhost:");
            return url.StartsWith("https://github.com/" + AppInfo.Repo + "/releases/download/", StringComparison.OrdinalIgnoreCase);
        }

        // devolve a última Release se ela for mais nova que este exe; null se já está em dia
        public static UpdateInfo Check()
        {
            string json;
            using (WebClient wc = NewClient())
            {
                wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                json = wc.DownloadString(ApiOverride ?? ApiLatest);
            }
            Dictionary<string, object> rel = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (rel == null) throw new InvalidDataException("resposta estranha do GitHub");

            UpdateInfo u = new UpdateInfo();
            u.Tag = Str(rel, "tag_name");
            u.Version = ParseTag(u.Tag);
            if (u.Version == null) throw new InvalidDataException("versão inválida na Release: " + u.Tag);
            if (u.Version <= Current) return null;

            string page = Str(rel, "html_url");
            u.PageUrl = page != null && page.StartsWith("https://github.com/" + AppInfo.Repo + "/", StringComparison.OrdinalIgnoreCase)
                ? page : PageLatest;
            object assets;
            if (rel.TryGetValue("assets", out assets) && assets is object[])
            {
                foreach (object o in (object[])assets)
                {
                    Dictionary<string, object> a = o as Dictionary<string, object>;
                    if (a == null || !string.Equals(Str(a, "name"), AssetName, StringComparison.OrdinalIgnoreCase)) continue;
                    u.DownloadUrl = Str(a, "browser_download_url");
                    object size;
                    if (a.TryGetValue("size", out size) && size != null) u.Size = Convert.ToInt64(size);
                    string digest = Str(a, "digest");
                    if (digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        u.Sha256 = digest.Substring(7).ToLowerInvariant();
                    break;
                }
            }
            return u;
        }

        // baixa, confere e troca o exe; devolve o caminho do exe (o mesmo de antes)
        public static string Install(UpdateInfo u)
        {
            if (u.DownloadUrl == null) throw new InvalidOperationException("a Release " + u.Tag + " não tem o " + AssetName);
            if (!TrustedDownload(u.DownloadUrl)) throw new InvalidOperationException("endereço de download inesperado");

            string exe = Application.ExecutablePath;
            string fresh = exe + ".new", old = exe + ".old";
            TryDelete(fresh);
            using (WebClient wc = NewClient()) wc.DownloadFile(u.DownloadUrl, fresh);
            try
            {
                byte[] data = File.ReadAllBytes(fresh);
                if (u.Size > 0 && data.Length != u.Size) throw new InvalidDataException("o download veio incompleto");
                if (u.Sha256 != null)
                {
                    StringBuilder hex = new StringBuilder();
                    using (SHA256 sha = SHA256.Create())
                        foreach (byte b in sha.ComputeHash(data)) hex.Append(b.ToString("x2"));
                    if (hex.ToString() != u.Sha256) throw new InvalidDataException("o arquivo baixado não confere com o do GitHub (SHA-256)");
                }
                // lê só o cabeçalho do exe novo (não executa nada): tem que ser o Chicote da versão anunciada
                Version got = Normalize(AssemblyName.GetAssemblyName(fresh).Version);
                if (got < u.Version)
                    throw new InvalidDataException("a Release " + u.Tag + " tem um Chicote.exe da versão " + Pretty(got));

                TryDelete(old);
                File.Move(exe, old);            // o Windows deixa renomear um exe que está rodando
                try { File.Move(fresh, exe); }
                catch { File.Move(old, exe); throw; }
            }
            catch { TryDelete(fresh); throw; }
            return exe;
        }

        public static void Relaunch(string exe)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, "--updated " + Process.GetCurrentProcess().Id);
            psi.UseShellExecute = false;
            psi.WorkingDirectory = Path.GetDirectoryName(exe);
            Process.Start(psi).Dispose();
        }

        public static void OpenPage(UpdateInfo u)
        {
            try { Process.Start(u != null && u.PageUrl != null ? u.PageUrl : PageLatest); } catch { }
        }

        // chamado pela versão nova: espera a antiga fechar e apaga o exe velho
        public static void FinishUpdate(string pidArg)
        {
            int pid;
            if (int.TryParse(pidArg, out pid))
            {
                try { using (Process p = Process.GetProcessById(pid)) p.WaitForExit(15000); }
                catch { } // já fechou
            }
            string old = Application.ExecutablePath + ".old";
            for (int i = 0; i < 20 && File.Exists(old); i++)
            {
                TryDelete(old);
                if (File.Exists(old)) Thread.Sleep(250);
            }
        }

        public static void CleanUp()
        {
            TryDelete(Application.ExecutablePath + ".old");
            TryDelete(Application.ExecutablePath + ".new");
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    // -----------------------------------------------------------------
    //  Gancho global do mouse: detecta os dois botões apertados juntos
    // -----------------------------------------------------------------
    static class MouseHook
    {
        public static event Action<Point> BothButtonsPressed;

        static IntPtr hookHandle = IntPtr.Zero;
        static readonly Native.LowLevelMouseProc callback = HookCallback; // mantém vivo (GC)
        static bool leftDown, rightDown, swallowRightUp;

        public static bool Install()
        {
            if (hookHandle != IntPtr.Zero) return true;
            hookHandle = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, callback, Native.GetModuleHandle(null), 0);
            return hookHandle != IntPtr.Zero;
        }

        public static void Uninstall()
        {
            if (hookHandle == IntPtr.Zero) return;
            Native.UnhookWindowsHookEx(hookHandle);
            hookHandle = IntPtr.Zero;
        }

        static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == Native.WM_LBUTTONDOWN || msg == Native.WM_RBUTTONDOWN)
                {
                    bool isLeft = msg == Native.WM_LBUTTONDOWN;
                    bool otherDown = isLeft ? rightDown : leftDown;

                    // proteção: se perdemos um "soltar botão", não deixa o estado ficar preso
                    if (otherDown && !Native.AnyMouseButtonPhysicallyDown())
                    {
                        otherDown = false;
                        leftDown = rightDown = false;
                    }

                    if (isLeft) leftDown = true; else { rightDown = true; swallowRightUp = false; }

                    if (otherDown)
                    {
                        Native.MSLLHOOKSTRUCT info = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(
                            lParam, typeof(Native.MSLLHOOKSTRUCT));
                        Action<Point> handler = BothButtonsPressed;
                        if (handler != null) handler(new Point(info.pt.x, info.pt.y));

                        // Esquerdo primeiro, direito depois: o direito faz parte do gesto e não chega ao
                        // programa embaixo do cursor, então nenhum menu de contexto abre. (Se o direito veio
                        // primeiro, ele já passou; segurar só o "soltar" deixaria o botão preso no Windows.)
                        if (!isLeft)
                        {
                            swallowRightUp = true;
                            return (IntPtr)1;
                        }
                    }
                }
                else if (msg == Native.WM_LBUTTONUP) leftDown = false;
                else if (msg == Native.WM_RBUTTONUP)
                {
                    rightDown = false;
                    if (swallowRightUp) { swallowRightUp = false; return (IntPtr)1; }
                }
            }
            return Native.CallNextHookEx(hookHandle, nCode, wParam, lParam);
        }
    }

    // -----------------------------------------------------------------
    //  Uma "arma": animação pré-calculada + som. Coordenadas relativas ao
    //  cursor (0,0), em pixels a 100% de escala.
    // -----------------------------------------------------------------
    interface IStrike
    {
        int FrameCount { get; }
        int HitFrame { get; }         // quadro do estalo / da pancada
        float HitTime { get; }
        PointF HitPoint { get; }
        RectangleF Bounds { get; }
        float Opacity(int f);
        void Draw(Graphics g, int f, float originX, float originY, float scale, bool mirror);
        PointF[] HitSamples();        // pontos que contam como "acertou" (para o Claude Code)
        byte[] BuildSound();
    }

    // -----------------------------------------------------------------
    //  Movimento do chicote (calculado uma vez, depois só tocado)
    // -----------------------------------------------------------------
    sealed class WhipAnimation : IStrike
    {
        public const float FramesPerSecond = 240f;
        public const int LashSegments = 24;

        // cada quadro: [0]=ponta de trás do cabo, [1]=mão, [2]=ponta do cabo, [3..]=trança
        public readonly List<PointF[]> Frames = new List<PointF[]>();
        public float[] TipSpeed;
        public float MaxTipSpeed;
        public int CrackFrame;
        public PointF CrackPoint;
        public RectangleF Bounds { get; private set; } // relativo à mão (0,0), em pixels a 100%

        public float CrackTime { get { return CrackFrame / FramesPerSecond; } }
        public float Duration { get { return Frames.Count / FramesPerSecond; } }

        public int FrameCount { get { return Frames.Count; } }
        public int HitFrame { get { return CrackFrame; } }
        public float HitTime { get { return CrackTime; } }
        public PointF HitPoint { get { return CrackPoint; } }
        public void Draw(Graphics g, int f, float originX, float originY, float scale, bool mirror)
        {
            Renderer.DrawFrame(g, this, f, originX, originY, scale, mirror);
        }
        public byte[] BuildSound() { return CrackSound.Build(this); }

        // por onde a ponta passa logo antes/depois do estalo
        public PointF[] HitSamples()
        {
            List<PointF> pts = new List<PointF>();
            for (int f = CrackFrame - 8; f <= CrackFrame + 3; f++)
            {
                if (f < 0 || f >= Frames.Count) continue;
                PointF[] fr = Frames[f];
                pts.Add(fr[fr.Length - 1]);
            }
            pts.Add(CrackPoint);
            return pts.ToArray();
        }

        // ---- parâmetros (unidades = pixels a 100% de escala; y para baixo) ----
        // ângulos em graus: 0 = para frente (direita), -90 = para cima, -180 = para trás
        const int Segs = LashSegments;
        const double SegLen = 12.0, HandleLen = 62.0, ButtLen = 12.0;
        const int SubSteps = 3;
        // mão: puxa para trás até T1, golpeia até T2, trava o pulso até T3, depois relaxa
        const double T1 = 0.15, T2 = 0.27, T3 = 0.33;
        // onda que percorre a trança (o "laço" que rola até a ponta e estala)
        const double WaveStart = 0.175, WaveGap = 0.0095, FlipTime = 0.075;
        const double AfterCrack = 0.62;

        public float Opacity(int f)
        {
            float t = f / FramesPerSecond;
            float fadeIn = Math.Min(1f, t / 0.05f);
            float remaining = (Frames.Count - 1 - f) / FramesPerSecond;
            float fadeOut = Math.Min(1f, remaining / 0.22f);
            return Math.Max(0f, Math.Min(fadeIn, fadeOut));
        }

        static double Lerp(double a, double b, double u) { return a + (b - a) * u; }
        static double SmoothStep(double u)
        {
            if (u <= 0) return 0;
            if (u >= 1) return 1;
            return u * u * (3 - 2 * u);
        }

        static void HandScript(double t, out double gx, out double gy, out double angDeg)
        {
            if (t < T1)
            {   // puxa para trás
                double u = SmoothStep(t / T1);
                angDeg = Lerp(-70, -130, u); gx = Lerp(0, -10, u); gy = Lerp(0, -6, u);
            }
            else if (t < T2)
            {   // golpe para frente, acelerando
                double u = (t - T1) / (T2 - T1);
                double e = u * u;
                angDeg = Lerp(-130, 5, e); gx = Lerp(-10, 14, e); gy = Lerp(-6, 6, e);
            }
            else if (t < T3)
            {   // trava o pulso
                double u = SmoothStep((t - T2) / (T3 - T2));
                angDeg = Lerp(5, -8, u); gx = 14; gy = 6;
            }
            else
            {   // relaxa
                double u = SmoothStep((t - T3) / 0.55);
                angDeg = Lerp(-8, 28, u); gx = Lerp(14, 8, u); gy = Lerp(6, 10, u);
            }
        }

        // ângulo de cada segmento da trança no tempo t
        static double SegmentAngle(int i, double t, double[] flipStart, double[] flipLen, double lastFlipEnd)
        {
            double q = i / (double)(Segs - 1);
            // pose inicial (erguido) -> esticado para trás, com a ponta atrasada
            double start = -90 - 110 * q;
            double back = -150 - 22 * q;
            double wind = Lerp(start, back, SmoothStep((t - 0.06 * q) / 0.13));
            if (t <= flipStart[i]) return wind;

            // depois do estalo a trança cai devagar
            double droop = 70 * SmoothStep((t - lastFlipEnd - 0.03) / 0.5) * Math.Pow(q, 0.9);
            double forward = 3 + 9 * q + droop;
            double end = flipStart[i] + flipLen[i];
            if (t > end)
            {   // a ponta passa do ponto e volta (o "chicotear")
                double k = t - end;
                forward += 28 * q * q * Math.Exp(-k / 0.07) * Math.Sin(2 * Math.PI * 8 * k);
            }
            return Lerp(wind, forward, SmoothStep((t - flipStart[i]) / flipLen[i]));
        }

        static PointF[] Pose(double t, double[] flipStart, double[] flipLen, double lastFlipEnd)
        {
            double gx, gy, ang;
            HandScript(t, out gx, out gy, out ang);
            double dx = Math.Cos(ang * Math.PI / 180), dy = Math.Sin(ang * Math.PI / 180);
            PointF[] pts = new PointF[Segs + 3];
            pts[0] = new PointF((float)(gx - dx * ButtLen), (float)(gy - dy * ButtLen));
            pts[1] = new PointF((float)gx, (float)gy);
            double x = gx + dx * HandleLen, y = gy + dy * HandleLen;
            pts[2] = new PointF((float)x, (float)y);
            for (int i = 0; i < Segs; i++)
            {
                double phi = SegmentAngle(i, t, flipStart, flipLen, lastFlipEnd) * Math.PI / 180;
                x += Math.Cos(phi) * SegLen;
                y += Math.Sin(phi) * SegLen;
                pts[i + 3] = new PointF((float)x, (float)y);
            }
            return pts;
        }

        public static WhipAnimation Build()
        {
            WhipAnimation a = new WhipAnimation();

            // cada segmento "vira" para frente um pouco depois do anterior, e cada vez mais rápido
            double[] flipStart = new double[Segs], flipLen = new double[Segs];
            double s = WaveStart;
            for (int i = 0; i < Segs; i++)
            {
                double q = i / (double)(Segs - 1);
                flipStart[i] = s;
                flipLen[i] = FlipTime * (1 - 0.8 * q);
                s += WaveGap * (1 - 0.75 * q);
            }
            double lastFlipEnd = flipStart[Segs - 1] + flipLen[Segs - 1];

            double dt = 1.0 / (FramesPerSecond * SubSteps);
            int total = (int)((lastFlipEnd + AfterCrack + 0.3) * FramesPerSecond);
            List<float> speeds = new List<float>(total);
            for (int f = 0; f < total; f++)
            {
                double t = f / (double)FramesPerSecond;
                PointF[] pts = Pose(t, flipStart, flipLen, lastFlipEnd);
                int tipIndex = pts.Length - 1;
                PointF last = Pose(t - SubSteps * dt, flipStart, flipLen, lastFlipEnd)[tipIndex];
                double frameMax = 0;
                for (int k = SubSteps - 1; k >= 0; k--)
                {
                    PointF cur = (k == 0 ? pts : Pose(t - k * dt, flipStart, flipLen, lastFlipEnd))[tipIndex];
                    double ddx = cur.X - last.X, ddy = cur.Y - last.Y;
                    frameMax = Math.Max(frameMax, Math.Sqrt(ddx * ddx + ddy * ddy) / dt);
                    last = cur;
                }
                a.Frames.Add(pts);
                speeds.Add((float)frameMax);
            }

            // o estalo acontece no instante em que a ponta está mais rápida
            int lo = (int)(T1 * FramesPerSecond);
            int hi = Math.Min(total - 1, (int)((lastFlipEnd + 0.1) * FramesPerSecond));
            int best = lo;
            for (int f = lo; f <= hi; f++) if (speeds[f] > speeds[best]) best = f;
            a.CrackFrame = best;
            PointF[] cf = a.Frames[best];
            a.CrackPoint = cf[cf.Length - 1];
            a.MaxTipSpeed = speeds[best];

            int end = Math.Min(total, best + (int)(AfterCrack * FramesPerSecond));
            a.Frames.RemoveRange(end, a.Frames.Count - end);
            a.TipSpeed = speeds.GetRange(0, end).ToArray();

            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (PointF[] fr in a.Frames)
                foreach (PointF p in fr)
                {
                    minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
                    minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
                }
            const float burst = 135f;
            minX = Math.Min(minX, a.CrackPoint.X - burst); maxX = Math.Max(maxX, a.CrackPoint.X + burst);
            minY = Math.Min(minY, a.CrackPoint.Y - burst); maxY = Math.Max(maxY, a.CrackPoint.Y + burst);
            a.Bounds = RectangleF.FromLTRB(minX - 14, minY - 14, maxX + 14, maxY + 14);
            return a;
        }
    }

    // -----------------------------------------------------------------
    //  Desenho de um quadro
    // -----------------------------------------------------------------
    static class Renderer
    {
        public static string CrackText = "CRACK!";

        static readonly Color LashOutline = Color.FromArgb(255, 36, 19, 8);
        static readonly Color LashBody = Color.FromArgb(255, 116, 68, 33);
        static readonly Color LashHighlight = Color.FromArgb(255, 176, 122, 70);
        static readonly Color FallOutline = Color.FromArgb(255, 92, 72, 48);
        static readonly Color FallBody = Color.FromArgb(255, 226, 206, 168);
        static readonly float[] Jitter = MakeJitter(64);
        static FontFamily textFamily;
        static FontStyle textStyle;

        static float[] MakeJitter(int count)
        {
            Random r = new Random(11);
            float[] j = new float[count];
            for (int i = 0; i < count; i++) j[i] = (float)r.NextDouble();
            return j;
        }

        static float Lerp(float a, float b, float u) { return a + (b - a) * u; }

        public static void DrawFrame(Graphics g, WhipAnimation a, int f, float originX, float originY, float scale, bool mirror)
        {
            if (f < 0) f = 0;
            if (f >= a.Frames.Count) f = a.Frames.Count - 1;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;

            GraphicsState state = g.Save();
            g.TranslateTransform(originX, originY);
            g.ScaleTransform(mirror ? -scale : scale, scale);
            DrawGhosts(g, a, f);
            DrawLash(g, a.Frames[f]);
            DrawHandle(g, a.Frames[f]);
            g.Restore(state);

            if (f >= a.CrackFrame)
            {
                float cx = originX + (mirror ? -a.CrackPoint.X : a.CrackPoint.X) * scale;
                float cy = originY + a.CrackPoint.Y * scale;
                DrawBurst(g, (f - a.CrackFrame) / WhipAnimation.FramesPerSecond, cx, cy, scale, mirror);
            }
        }

        static PointF[] LashPoints(PointF[] frame)
        {
            PointF[] p = new PointF[frame.Length - 2];
            Array.Copy(frame, 2, p, 0, p.Length);
            return p;
        }

        static PointF[] Chaikin(PointF[] p)
        {
            List<PointF> r = new List<PointF>(p.Length * 2 + 2);
            r.Add(p[0]);
            for (int i = 0; i < p.Length - 1; i++)
            {
                PointF a = p[i], b = p[i + 1];
                r.Add(new PointF(a.X * 0.75f + b.X * 0.25f, a.Y * 0.75f + b.Y * 0.25f));
                r.Add(new PointF(a.X * 0.25f + b.X * 0.75f, a.Y * 0.25f + b.Y * 0.75f));
            }
            r.Add(p[p.Length - 1]);
            return r.ToArray();
        }

        static Pen RoundPen(Color c, float width)
        {
            Pen p = new Pen(c, width);
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            return p;
        }

        // rastro de movimento quando a ponta está rápida
        static void DrawGhosts(Graphics g, WhipAnimation a, int f)
        {
            if (a.MaxTipSpeed <= 0) return;
            for (int j = 8; j >= 1; j--)
            {
                int k = f - j;
                if (k < 0) continue;
                float sp = a.TipSpeed[k] / a.MaxTipSpeed;
                float strength = Math.Min(1f, Math.Max(0f, (sp - 0.2f) / 0.45f));
                if (strength < 0.02f) continue;
                int alpha = (int)(115 * strength * (1f - j / 9f));
                using (Pen p = RoundPen(Color.FromArgb(alpha, 150, 100, 55), 2.4f))
                    g.DrawLines(p, Chaikin(LashPoints(a.Frames[k])));
            }
        }

        static void DrawLash(Graphics g, PointF[] frame)
        {
            PointF[] s = Chaikin(Chaikin(LashPoints(frame)));
            int m = s.Length;
            const float fallStart = 0.86f;
            for (int pass = 0; pass < 3; pass++)
            {
                for (int i = 0; i < m - 1; i++)
                {
                    float u = i / (float)(m - 2);
                    bool fall = u > fallStart;
                    float width = fall ? 1.3f : Lerp(6.2f, 1.9f, u / fallStart);
                    Color c;
                    float pw;
                    if (pass == 0) { c = fall ? FallOutline : LashOutline; pw = width + 1.8f; }
                    else if (pass == 1) { c = fall ? FallBody : LashBody; pw = width; }
                    else
                    {
                        if (fall || width < 2.4f) continue;
                        c = LashHighlight; pw = width * 0.3f;
                    }
                    using (Pen p = RoundPen(c, pw)) g.DrawLine(p, s[i], s[i + 1]);
                }
            }

            // fiapos na ponta
            PointF tip = s[m - 1], pre = s[m - 4];
            float dx = tip.X - pre.X, dy = tip.Y - pre.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len > 0.001f) { dx /= len; dy /= len; } else { dx = 1; dy = 0; }
            float[] angs = { -30f, -12f, 8f, 26f };
            float[] lens = { 6f, 9f, 8f, 5.5f };
            for (int pass = 0; pass < 2; pass++)
            {
                using (Pen p = RoundPen(pass == 0 ? FallOutline : Color.FromArgb(255, 242, 230, 204), pass == 0 ? 1.9f : 0.9f))
                {
                    for (int i = 0; i < angs.Length; i++)
                    {
                        double r = angs[i] * Math.PI / 180;
                        float rx = (float)(dx * Math.Cos(r) - dy * Math.Sin(r));
                        float ry = (float)(dx * Math.Sin(r) + dy * Math.Cos(r));
                        g.DrawLine(p, tip, new PointF(tip.X + rx * lens[i], tip.Y + ry * lens[i]));
                    }
                }
            }
        }

        static void DrawHandle(Graphics g, PointF[] frame)
        {
            PointF butt = frame[0], tip = frame[2];
            float dx = tip.X - butt.X, dy = tip.Y - butt.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 0.001f) return;
            dx /= len; dy /= len;
            float nx = -dy, ny = dx;

            using (Pen p = RoundPen(Color.FromArgb(255, 20, 11, 4), 10.6f)) g.DrawLine(p, butt, tip);
            using (Pen p = RoundPen(Color.FromArgb(255, 74, 43, 20), 8.4f)) g.DrawLine(p, butt, tip);
            using (Pen p = RoundPen(Color.FromArgb(255, 124, 82, 45), 1.3f))
            {
                for (float d = 3.5f; d < len - 2.5f; d += 4.2f)
                {
                    float cx = butt.X + dx * d, cy = butt.Y + dy * d;
                    g.DrawLine(p, cx + nx * 3.4f - dx * 1.7f, cy + ny * 3.4f - dy * 1.7f,
                                  cx - nx * 3.4f + dx * 1.7f, cy - ny * 3.4f + dy * 1.7f);
                }
            }

            float r = 5.6f;
            using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 44, 25, 11))) g.FillEllipse(b, butt.X - r, butt.Y - r, 2 * r, 2 * r);
            using (Pen p = new Pen(Color.FromArgb(255, 18, 9, 3), 1.3f)) g.DrawEllipse(p, butt.X - r, butt.Y - r, 2 * r, 2 * r);

            float k = 4.4f;
            using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 98, 60, 30))) g.FillEllipse(b, tip.X - k, tip.Y - k, 2 * k, 2 * k);
            using (Pen p = new Pen(Color.FromArgb(255, 30, 16, 6), 1.2f)) g.DrawEllipse(p, tip.X - k, tip.Y - k, 2 * k, 2 * k);
        }

        public static float EaseOutBack(float x)
        {
            const float c1 = 1.70158f, c3 = c1 + 1f;
            float t = x - 1f;
            return 1f + c3 * t * t * t + c1 * t * t;
        }

        // explosão do estalo (em pixels de tela, sem espelhar)
        static void DrawBurst(Graphics g, float age, float cx, float cy, float s, bool mirror)
        {
            const float life = 0.32f;
            float u = age / life;
            if (u < 1f)
            {
                float e = 1f - (float)Math.Pow(1f - u, 3);
                float inv = 1f - u;

                float r = (12f + 40f * e) * s;
                using (GraphicsPath path = new GraphicsPath())
                {
                    path.AddEllipse(cx - r, cy - r, 2 * r, 2 * r);
                    using (PathGradientBrush br = new PathGradientBrush(path))
                    {
                        br.CenterColor = Color.FromArgb((int)(255 * inv * inv), 255, 255, 236);
                        br.SurroundColors = new Color[] { Color.FromArgb(0, 255, 200, 60) };
                        g.FillPath(br, path);
                    }
                }

                // anel de choque e raios: contorno laranja por baixo para aparecer também em fundo branco
                float rr = (10f + 115f * e) * s;
                float ringW = Math.Max(0.5f, 3.5f * inv * s);
                using (Pen p = new Pen(Color.FromArgb((int)(150 * inv), 235, 120, 20), ringW + 2f * s))
                    g.DrawEllipse(p, cx - rr, cy - rr, 2 * rr, 2 * rr);
                using (Pen p = new Pen(Color.FromArgb((int)(200 * inv), 255, 250, 230), ringW))
                    g.DrawEllipse(p, cx - rr, cy - rr, 2 * rr, 2 * rr);

                for (int pass = 0; pass < 2; pass++)
                {
                    for (int i = 0; i < 12; i++)
                    {
                        double ang = (i * 30 + (Jitter[i] - 0.5f) * 18) * Math.PI / 180;
                        float lf = 0.6f + 0.4f * Jitter[i + 20];
                        float r1 = (6f + 38f * e) * s, r2 = (16f + 80f * e * lf) * s;
                        float ca = (float)Math.Cos(ang), sa = (float)Math.Sin(ang);
                        float rw = (0.6f + 3.0f * inv) * s;
                        Color rc = pass == 0 ? Color.FromArgb((int)(220 * inv), 230, 110, 10) : Color.FromArgb((int)(255 * inv), 255, 246, 190);
                        using (Pen p = RoundPen(rc, pass == 0 ? rw + 2.2f * s : rw))
                            g.DrawLine(p, cx + ca * r1, cy + sa * r1, cx + ca * r2, cy + sa * r2);
                    }
                }

                using (SolidBrush b = new SolidBrush(Color.FromArgb((int)(230 * inv), 255, 210, 90)))
                {
                    for (int i = 0; i < 9; i++)
                    {
                        double ang = (i * 40 + (Jitter[i + 40] - 0.5f) * 30) * Math.PI / 180;
                        float dist = (14f + (60f + 40f * Jitter[i + 50]) * e) * s;
                        float pr = (2.4f * inv + 0.4f) * s;
                        float px = cx + (float)Math.Cos(ang) * dist, py = cy + (float)Math.Sin(ang) * dist;
                        g.FillEllipse(b, px - pr, py - pr, 2 * pr, 2 * pr);
                    }
                }
            }

            const float textLife = 0.6f;
            float v = age / textLife;
            if (v < 1f)
            {
                float pop = v < 0.18f ? EaseOutBack(v / 0.18f) : 1f;
                float alpha = v < 0.6f ? 1f : 1f - (v - 0.6f) / 0.4f;
                float px = 36f * s * pop;
                if (px >= 2f)
                {
                    float tx = cx + (mirror ? -10f : 10f) * s;
                    float ty = cy - (52f + 18f * v) * s;
                    DrawText(g, CrackText, tx, ty, px, mirror ? 8f : -8f, alpha, s);
                }
            }
        }

        public static void DrawText(Graphics g, string text, float x, float y, float px, float rotation, float alpha, float s)
        {
            if (textFamily == null)
            {
                try { textFamily = new FontFamily("Impact"); textStyle = FontStyle.Regular; }
                catch { textFamily = FontFamily.GenericSansSerif; textStyle = FontStyle.Bold; }
            }
            int a = Math.Max(0, Math.Min(255, (int)(255 * alpha)));
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddString(text, textFamily, (int)textStyle, px, PointF.Empty, StringFormat.GenericTypographic);
                RectangleF b = path.GetBounds();
                using (Matrix m = new Matrix())
                {
                    m.Translate(x, y);
                    m.Rotate(rotation);
                    m.Translate(-b.X - b.Width / 2, -b.Y - b.Height / 2);
                    path.Transform(m);
                }
                using (Pen p = new Pen(Color.FromArgb(a, 52, 20, 4), 4.5f * s))
                {
                    p.LineJoin = LineJoin.Round;
                    g.DrawPath(p, path);
                }
                RectangleF tb = path.GetBounds();
                tb.Inflate(1, 1);
                using (LinearGradientBrush br = new LinearGradientBrush(tb, Color.FromArgb(a, 255, 240, 120),
                    Color.FromArgb(a, 255, 128, 20), LinearGradientMode.Vertical))
                    g.FillPath(br, path);
            }
        }
    }

    // -----------------------------------------------------------------
    //  Som do estalo: usa estalo.wav (ao lado do .exe, ou o embutido no
    //  .exe) e alinha a estalada com o momento do estalo na animação.
    //  Se não houver arquivo, usa o som sintetizado.
    // -----------------------------------------------------------------
    static class CrackSound
    {
        public const string FileName = "estalo.wav";
        public static string Source = "sintetizado";

        public static byte[] Build(WhipAnimation a)
        {
            try
            {
                string src;
                byte[] raw = LoadRaw(FileName, out src);
                if (raw != null)
                {
                    int rate;
                    double[] clip = ReadWav(raw, out rate);
                    byte[] wav = Align(clip, rate, a.CrackTime);
                    Source = src;
                    return wav;
                }
            }
            catch (Exception ex) { Debug.WriteLine(ex); }
            Source = "sintetizado";
            return SoundSynth.BuildWav(a);
        }

        // procura o arquivo ao lado do .exe; se não houver, usa o embutido no .exe
        public static byte[] LoadRaw(string fileName, out string source)
        {
            source = null;
            string file = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), fileName);
            if (File.Exists(file))
            {
                source = file;
                return File.ReadAllBytes(file);
            }
            using (Stream s = typeof(CrackSound).Assembly.GetManifestResourceStream(fileName))
            {
                if (s == null) return null;
                MemoryStream ms = new MemoryStream();
                s.CopyTo(ms);
                source = "embutido no .exe";
                return ms.ToArray();
            }
        }

        // lê WAV PCM 16 bits (mono ou estéreo) e devolve mono
        public static double[] ReadWav(byte[] b, out int rate)
        {
            int cue;
            return ReadWav(b, out rate, out cue);
        }

        // cue = primeira marcação ("cue point") do arquivo, em amostras; -1 se não houver
        public static double[] ReadWav(byte[] b, out int rate, out int cue)
        {
            if (b.Length < 12 || Encoding.ASCII.GetString(b, 0, 4) != "RIFF" || Encoding.ASCII.GetString(b, 8, 4) != "WAVE")
                throw new InvalidDataException("não é um arquivo WAV");
            int pos = 12, channels = 1, bits = 16, dataPos = -1, dataSize = 0;
            rate = 44100;
            cue = -1;
            while (pos + 8 <= b.Length)
            {
                string id = Encoding.ASCII.GetString(b, pos, 4);
                int size = BitConverter.ToInt32(b, pos + 4);
                if (id == "fmt ")
                {
                    channels = BitConverter.ToInt16(b, pos + 10);
                    rate = BitConverter.ToInt32(b, pos + 12);
                    bits = BitConverter.ToInt16(b, pos + 22);
                }
                else if (id == "data")
                {
                    dataPos = pos + 8;
                    dataSize = Math.Min(size, b.Length - pos - 8);
                }
                else if (id == "cue " && size >= 28 && pos + 8 + 28 <= b.Length && BitConverter.ToInt32(b, pos + 8) > 0)
                {
                    cue = BitConverter.ToInt32(b, pos + 8 + 4 + 20);
                }
                pos += 8 + size + (size & 1);
            }
            if (dataPos < 0) throw new InvalidDataException("WAV sem dados");
            if (bits != 16 || channels < 1) throw new InvalidDataException("o WAV precisa ser PCM 16 bits");
            int frames = dataSize / (2 * channels);
            double[] o = new double[frames];
            for (int i = 0; i < frames; i++)
            {
                double sum = 0;
                for (int c = 0; c < channels; c++) sum += BitConverter.ToInt16(b, dataPos + (i * channels + c) * 2);
                o[i] = sum / channels / 32768.0;
            }
            if (cue >= frames) cue = -1;
            return o;
        }

        // primeira amostra com pelo menos metade do volume máximo
        public static int FindOnset(double[] clip)
        {
            double peak = 0;
            foreach (double v in clip) peak = Math.Max(peak, Math.Abs(v));
            if (peak <= 0) throw new InvalidDataException("áudio vazio");
            for (int i = 0; i < clip.Length; i++)
                if (Math.Abs(clip[i]) >= peak * 0.5) return i;
            return 0;
        }

        // põe silêncio antes para o ataque da estalada cair no instante do estalo
        public static byte[] Align(double[] clip, int rate, double crackTime)
        {
            return PlaceAt(clip, rate, FindOnset(clip), crackTime);
        }

        // faz a amostra "onset" do clipe tocar exatamente no instante "crackTime"
        public static byte[] PlaceAt(double[] clip, int rate, int onset, double crackTime)
        {
            int lead = (int)Math.Round(crackTime * rate) - onset;
            int skip = lead < 0 ? -lead : 0;
            if (lead < 0) lead = 0;
            int len = lead + clip.Length - skip;
            int fade = rate / 500;

            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + len * 2); w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)1);
                w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write(len * 2);
                for (int i = 0; i < lead; i++) w.Write((short)0);
                for (int i = skip; i < clip.Length; i++)
                {
                    double v = clip[i];
                    if (skip > 0 && i - skip < fade) v *= (i - skip) / (double)fade;
                    w.Write((short)Math.Round(Math.Max(-1, Math.Min(1, v)) * 32767));
                }
                w.Flush();
                return ms.ToArray();
            }
        }
    }

    // -----------------------------------------------------------------
    //  Som sintetizado (reserva, caso não haja estalo.wav)
    // -----------------------------------------------------------------
    static class SoundSynth
    {
        // chinelada sintetizada (reserva, caso não haja muleque.wav)
        public static byte[] BuildSlap(double hitTime, double duration)
        {
            const int rate = 44100;
            int len = (int)((duration + 0.1) * rate);
            double[] buf = new double[len];
            Random rnd = new Random(3);

            // "vuuush" do chinelo descendo
            double lp1 = 0, lp2 = 0;
            for (int i = 0; i < len; i++)
            {
                double t = i / (double)rate;
                double u = (t - (hitTime - 0.13)) / 0.13;
                if (u < 0 || u > 1) continue;
                double fc = 300 + 2500 * u * u;
                double alpha = 1 - Math.Exp(-2 * Math.PI * fc / rate);
                double noise = rnd.NextDouble() * 2 - 1;
                lp1 += (noise - lp1) * alpha;
                lp2 += (lp1 - lp2) * 0.02;
                buf[i] += (lp1 - lp2) * 0.5 * u * u;
            }

            // PLAFT: tapa na pele + "toc" da madeira
            int hi = (int)(hitTime * rate);
            double lpA = 0, hpA = 0;
            for (int i = hi; i < len; i++)
            {
                double dt = (i - hi) / (double)rate;
                double noise = rnd.NextDouble() * 2 - 1;
                double v = noise * 1.4 * (dt < 0.003 ? 1.0 : Math.Exp(-(dt - 0.003) / 0.014));
                lpA += (noise - lpA) * 0.25;
                hpA += (lpA - hpA) * 0.04;
                v += (lpA - hpA) * 2.0 * Math.Exp(-dt / 0.04);
                v += Math.Sin(2 * Math.PI * 430 * dt) * 0.7 * Math.Exp(-dt / 0.03);
                v += Math.Sin(2 * Math.PI * 160 * dt) * 0.6 * Math.Exp(-dt / 0.05) * (1 - Math.Exp(-dt / 0.001));
                buf[i] += v;
            }

            double peak = 1e-9;
            foreach (double v in buf) peak = Math.Max(peak, Math.Abs(v));
            for (int i = 0; i < len; i++) buf[i] = Math.Tanh(3.0 * buf[i] / peak) / Math.Tanh(3.0) * 0.98;
            return ToWav(buf, rate);
        }

        public static byte[] ToWav(double[] buf, int rate)
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                int len = buf.Length;
                bw.Write(Encoding.ASCII.GetBytes("RIFF")); bw.Write(36 + len * 2); bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt ")); bw.Write(16); bw.Write((short)1); bw.Write((short)1);
                bw.Write(rate); bw.Write(rate * 2); bw.Write((short)2); bw.Write((short)16);
                bw.Write(Encoding.ASCII.GetBytes("data")); bw.Write(len * 2);
                for (int i = 0; i < len; i++)
                    bw.Write((short)Math.Round(Math.Max(-1, Math.Min(1, buf[i])) * 32767));
                bw.Flush();
                return ms.ToArray();
            }
        }

        public static byte[] BuildWav(WhipAnimation a)
        {
            const int rate = 44100;
            int len = (int)((a.Duration + 0.1) * rate);
            double[] buf = new double[len];
            Random rnd = new Random(7);
            double crackT = a.CrackTime;

            // "vuuush" do chicote cortando o ar: acompanha a velocidade da ponta
            double lp1 = 0, lp2 = 0;
            double hpAlpha = 1 - Math.Exp(-2 * Math.PI * 150.0 / rate);
            for (int i = 0; i < len; i++)
            {
                double t = i / (double)rate;
                double fi = t * WhipAnimation.FramesPerSecond;
                int f0 = Math.Min((int)fi, a.TipSpeed.Length - 1);
                int f1 = Math.Min(f0 + 1, a.TipSpeed.Length - 1);
                double frac = Math.Min(1, fi - f0);
                double sp = a.TipSpeed[f0] + (a.TipSpeed[f1] - a.TipSpeed[f0]) * frac;
                double sn = a.MaxTipSpeed > 0 ? sp / a.MaxTipSpeed : 0;
                if (t > crackT) sn *= Math.Exp(-(t - crackT) / 0.04);
                double fc = 200 + 4200 * sn;
                double alpha = 1 - Math.Exp(-2 * Math.PI * fc / rate);
                double noise = rnd.NextDouble() * 2 - 1;
                lp1 += (noise - lp1) * alpha;
                lp2 += (lp1 - lp2) * hpAlpha;
                buf[i] += (lp1 - lp2) * 0.9 * Math.Pow(sn, 1.5);
            }

            // o ESTALO: onda de choque + estouro de ruído + baque grave + cauda
            int ci = (int)(crackT * rate);
            double[] crack = new double[len];
            double lpA = 0, hpA = 0, lpB = 0, phase = 0;
            for (int i = ci; i < len; i++)
            {
                double dtc = (i - ci) / (double)rate;
                double noise = rnd.NextDouble() * 2 - 1;
                double v = 0;

                // onda de choque (a ponta passando da velocidade do som)
                const double nWave = 0.0006;
                if (dtc < nWave) v += 1.6 * (1.0 - 2.0 * dtc / nWave);

                // estouro: ruído cheio que segura 4 ms e cai
                double snapEnv = dtc < 0.004 ? 1.0 : Math.Exp(-(dtc - 0.004) / 0.012);
                v += noise * 1.3 * snapEnv;

                // "corpo" do estalo, nos médios
                lpA += (noise - lpA) * 0.3;
                hpA += (lpA - hpA) * 0.03;
                v += (lpA - hpA) * 1.8 * Math.Exp(-dtc / 0.035);

                // baque grave curto, como um tiro (150 Hz caindo para 60 Hz)
                double freq = 60 + 90 * Math.Exp(-dtc / 0.015);
                phase += 2 * Math.PI * freq / rate;
                v += Math.Sin(phase) * 0.55 * Math.Exp(-dtc / 0.028) * (1 - Math.Exp(-dtc / 0.0008));

                // cauda (reverberação)
                lpB += (noise - lpB) * 0.05;
                v += lpB * 1.2 * Math.Exp(-dtc / 0.15);

                crack[i] = v;
            }

            // eco batendo na parede
            int echo1 = (int)(0.075 * rate), echo2 = (int)(0.16 * rate);
            for (int i = 0; i < len; i++)
            {
                double v = crack[i];
                if (i >= echo1) v += 0.45 * crack[i - echo1];
                if (i >= echo2) v += 0.2 * crack[i - echo2];
                buf[i] += v;
            }

            // saturação: deixa o estalo "estourado" e bem mais alto
            double peak = 1e-9;
            for (int i = 0; i < len; i++) peak = Math.Max(peak, Math.Abs(buf[i]));
            const double drive = 3.0;
            for (int i = 0; i < len; i++) buf[i] = Math.Tanh(drive * buf[i] / peak) / Math.Tanh(drive);
            peak = 1e-9;
            for (int i = 0; i < len; i++) peak = Math.Max(peak, Math.Abs(buf[i]));
            double gain = 0.98 / peak;

            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + len * 2);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((short)1);      // PCM
                bw.Write((short)1);      // mono
                bw.Write(rate);
                bw.Write(rate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(len * 2);
                for (int i = 0; i < len; i++)
                {
                    double v = Math.Max(-1, Math.Min(1, buf[i] * gain));
                    bw.Write((short)Math.Round(v * 32767));
                }
                bw.Flush();
                return ms.ToArray();
            }
        }
    }

    // -----------------------------------------------------------------
    //  Havaiana de pau: o chinelo de madeira sobe na mão, treme de raiva
    //  enquanto o pai grita "AAAAAAH..." e desce no "...MULEQUE!" bem no
    //  ponto do cursor. Coordenadas relativas ao cursor (0,0).
    // -----------------------------------------------------------------
    sealed class HavaianaAnimation : IStrike
    {
        public const string SoundFile = "muleque.wav";
        public const string HitText = "PLAFT!";
        public static string SoundSource = "sintetizado";

        const float Fps = WhipAnimation.FramesPerSecond;
        const double QuickHit = 0.29;   // sem marcação no som: pancada logo de cara
        const double SoundLead = 0.03;  // o grito começa 30 ms depois do clique
        const double MaxHit = 3.0;
        const double AfterHit = 0.75;
        const float HitAngle = 16f;     // ângulo do chinelo na pancada (0 = para a direita)
        public const float AngerX = -168f, AngerY = -66f;

        float[] px, py, ang, sl, sw, speed, anger;
        float maxSpeed;
        int hitFrame;
        byte[] wav;
        double tRaise, tCock, tSwing, tHit;

        public int FrameCount { get { return px.Length; } }
        public int HitFrame { get { return hitFrame; } }
        public float HitTime { get { return hitFrame / Fps; } }
        public PointF HitPoint { get { return PointF.Empty; } }
        public RectangleF Bounds { get; private set; }
        public byte[] BuildSound() { return wav; }

        public float Opacity(int f)
        {
            float t = f / Fps;
            float fadeIn = Math.Min(1f, t / 0.04f);
            float remaining = (FrameCount - 1 - f) / Fps;
            float fadeOut = Math.Min(1f, remaining / 0.25f);
            return Math.Max(0f, Math.Min(fadeIn, fadeOut));
        }

        static double Lerp(double a, double b, double u) { return a + (b - a) * u; }
        static double Smooth(double u)
        {
            if (u <= 0) return 0;
            if (u >= 1) return 1;
            return u * u * (3 - 2 * u);
        }
        static float Clamp01(float v) { return v < 0 ? 0 : (v > 1 ? 1 : v); }

        public static HavaianaAnimation Build()
        {
            HavaianaAnimation h = new HavaianaAnimation();
            double hit = h.LoadSound();
            h.tHit = hit;
            h.tSwing = hit - 0.13;
            h.tCock = Math.Max(0.07, h.tSwing - 0.09);
            h.tRaise = Math.Min(0.12, h.tCock);
            h.hitFrame = (int)Math.Ceiling(hit * Fps);

            int n = (int)Math.Ceiling((hit + AfterHit) * Fps);
            h.px = new float[n]; h.py = new float[n]; h.ang = new float[n];
            h.sl = new float[n]; h.sw = new float[n]; h.speed = new float[n]; h.anger = new float[n];
            bool longHold = h.tCock - h.tRaise > 0.3;
            for (int f = 0; f < n; f++)
            {
                double t = f / (double)Fps, x, y, a, l, w;
                h.Pose(t, out x, out y, out a, out l, out w);
                h.px[f] = (float)x; h.py[f] = (float)y; h.ang[f] = (float)a;
                h.sl[f] = (float)l; h.sw[f] = (float)w;
                h.anger[f] = longHold ? (float)(Smooth((t - h.tRaise) / 0.1) * (1 - Smooth((t - h.tCock) / 0.06))) : 0f;
            }

            // velocidade da ponta do chinelo (para o borrão de movimento)
            for (int f = 1; f < n; f++)
            {
                PointF a = h.ToAnim(f - 1, HavaianaArt.ToeX, 0), b = h.ToAnim(f, HavaianaArt.ToeX, 0);
                float dx = b.X - a.X, dy = b.Y - a.Y;
                h.speed[f] = (float)Math.Sqrt(dx * dx + dy * dy) * Fps;
                if (f <= h.hitFrame) h.maxSpeed = Math.Max(h.maxSpeed, h.speed[f]);
            }

            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            PointF[] probe = HavaianaArt.BoundsProbe();
            for (int f = 0; f < n; f++)
                foreach (PointF p in probe)
                {
                    PointF q = h.ToAnim(f, p.X, p.Y);
                    minX = Math.Min(minX, q.X); maxX = Math.Max(maxX, q.X);
                    minY = Math.Min(minY, q.Y); maxY = Math.Max(maxY, q.Y + 7);
                }
            // estrela da pancada, texto, estrelinhas e o símbolo de raiva
            minX = Math.Min(minX, -125); maxX = Math.Max(maxX, 140);
            minY = Math.Min(minY, -150); maxY = Math.Max(maxY, 115);
            if (longHold)
            {
                minX = Math.Min(minX, AngerX - 26); minY = Math.Min(minY, AngerY - 26);
            }
            h.Bounds = RectangleF.FromLTRB(minX - 12, minY - 12, maxX + 12, maxY + 12);
            return h;
        }

        // carrega muleque.wav: se tiver marcação (cue), a pancada cai nela
        double LoadSound()
        {
            try
            {
                string src;
                byte[] raw = CrackSound.LoadRaw(SoundFile, out src);
                if (raw != null)
                {
                    int rate, cue;
                    double[] clip = CrackSound.ReadWav(raw, out rate, out cue);
                    int onset = CrackSound.FindOnset(clip);
                    double hit = QuickHit;
                    if (cue > onset)
                    {
                        hit = Math.Min(MaxHit, Math.Max(QuickHit, SoundLead + (cue - onset) / (double)rate));
                        wav = CrackSound.PlaceAt(clip, rate, cue, hit);
                    }
                    else wav = CrackSound.PlaceAt(clip, rate, onset, SoundLead);
                    SoundSource = src;
                    return hit;
                }
            }
            catch (Exception ex) { Debug.WriteLine(ex); }
            SoundSource = "sintetizado";
            wav = SoundSynth.BuildSlap(QuickHit, QuickHit + AfterHit);
            return QuickHit;
        }

        // segurando lá em cima, tremendo de raiva
        void HoldPose(double t, out double x, out double y, out double a)
        {
            double tau = t - tRaise;
            double env = Smooth(tau / 0.12);
            a = -95 + env * (7 * Math.Sin(2 * Math.PI * 2.3 * tau) + 3.5 * Math.Sin(2 * Math.PI * 13 * tau + 1.3));
            x = -118 + env * 2.2 * Math.Sin(2 * Math.PI * 11 * tau);
            y = -40 + env * 1.8 * Math.Sin(2 * Math.PI * 9.5 * tau + 0.7);
        }

        // x,y = mão (segura o calcanhar); a = ângulo (0 = direita, -90 = para cima);
        // l,w = escala do chinelo no comprimento e na largura
        void Pose(double t, out double x, out double y, out double a, out double l, out double w)
        {
            l = 1; w = 0.92;
            double reach = HavaianaArt.HitX - HavaianaArt.GripX;
            double hr = HitAngle * Math.PI / 180;
            if (t < tRaise)
            {   // levanta
                double u = Smooth(t / tRaise);
                a = Lerp(-55, -95, u); x = Lerp(-104, -118, u); y = Lerp(-24, -40, u);
            }
            else if (t < tCock) HoldPose(t, out x, out y, out a);
            else if (t < tSwing)
            {   // arma para trás
                double hx, hy, ha;
                HoldPose(tCock, out hx, out hy, out ha);
                double u = Smooth((t - tCock) / (tSwing - tCock));
                a = Lerp(ha, -170, u); x = Lerp(hx, -131, u); y = Lerp(hy, -61, u);
            }
            else if (t < tHit)
            {   // desce com tudo, acelerando
                double u = (t - tSwing) / (tHit - tSwing);
                double e = Math.Pow(u, 2.6), m = Math.Pow(u, 1.6);
                a = Lerp(-170, HitAngle, e);
                x = Lerp(-131, -reach * Math.Cos(hr), m); y = Lerp(-61, -reach * Math.Sin(hr), m);
                w = Lerp(0.92, 1.0, e);
            }
            else
            {
                double age = t - tHit;
                const double contact = 0.07, back = 0.26;
                // achata na pancada
                double k = age < contact ? Math.Exp(-age / 0.025) * (1 - Smooth(age / contact)) : 0;
                l = 1 - 0.07 * k; w = 1 + 0.2 * k;
                double cx = -reach * l * Math.Cos(hr), cy = -reach * l * Math.Sin(hr);
                if (age < contact) { a = HitAngle; x = cx; y = cy; }
                else
                {   // quica para cima, balança e vai embora
                    double v = age - contact;
                    double u = Smooth(v / back);
                    double wob = 9 * Math.Exp(-v / 0.12) * Math.Sin(2 * Math.PI * 4.5 * v);
                    double lift = Smooth((v - back) / 0.45);
                    a = Lerp(HitAngle, -30, u) + wob;
                    x = cx - 6 * u - 10 * lift; y = cy - 16 * u - 22 * lift;
                }
            }
        }

        // ponto do chinelo (coordenadas do desenho) -> coordenadas da animação
        PointF ToAnim(int f, float lx, float ly)
        {
            double a = ang[f] * Math.PI / 180;
            double x = (lx - HavaianaArt.GripX) * sl[f], y = ly * sw[f];
            double ca = Math.Cos(a), sa = Math.Sin(a);
            return new PointF((float)(px[f] + x * ca - y * sa), (float)(py[f] + x * sa + y * ca));
        }

        Matrix LocalMatrix(int f)
        {
            Matrix m = new Matrix();
            m.Translate(px[f], py[f]);
            m.Rotate(ang[f]);
            m.Scale(sl[f], sw[f]);
            m.Translate(-HavaianaArt.GripX, 0);
            return m;
        }

        public PointF[] HitSamples()
        {
            List<PointF> pts = new List<PointF>();
            for (float lx = 56; lx <= HavaianaArt.ToeX; lx += 13) pts.Add(ToAnim(hitFrame, lx, 0));
            pts.Add(ToAnim(hitFrame, HavaianaArt.HitX, -20));
            pts.Add(ToAnim(hitFrame, HavaianaArt.HitX, 20));
            pts.Add(PointF.Empty);
            return pts.ToArray();
        }

        public void Draw(Graphics g, int f, float originX, float originY, float scale, bool mirror)
        {
            if (f < 0) f = 0;
            if (f >= FrameCount) f = FrameCount - 1;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            float age = (f - hitFrame) / Fps;

            if (age >= 0) HavaianaArt.DrawImpactBack(g, age, originX, originY, scale);

            GraphicsState st = g.Save();
            g.TranslateTransform(originX, originY);
            g.ScaleTransform(mirror ? -scale : scale, scale);
            DrawTrails(g, f);
            using (Matrix m = LocalMatrix(f)) HavaianaArt.Draw(g, m, false, 6f);
            if (anger[f] > 0.01f)
            {
                float pulse = 1f + 0.18f * (float)Math.Sin(2 * Math.PI * 4 * f / Fps);
                HavaianaArt.DrawAnger(g, AngerX, AngerY, 13f * pulse, anger[f]);
            }
            g.Restore(st);

            if (age >= 0) HavaianaArt.DrawImpactFront(g, age, originX, originY, scale, mirror);
        }

        static Pen RoundPen(Color c, float width)
        {
            Pen p = new Pen(c, width);
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            return p;
        }

        // borrão de movimento: cópias apagadas do chinelo e linhas de velocidade
        void DrawTrails(Graphics g, int f)
        {
            if (maxSpeed <= 0) return;
            int last = Math.Min(f, hitFrame);
            float fadeAfter = f > hitFrame ? (float)Math.Exp(-(f - hitFrame) / (0.05 * Fps)) : 1f;
            if (fadeAfter < 0.02f) return;

            for (int j = 3; j >= 1; j--)
            {
                int k = last - 2 * j;
                if (k < 0) continue;
                float s = Clamp01((speed[k] / maxSpeed - 0.25f) / 0.5f) * fadeAfter;
                if (s < 0.02f) continue;
                using (Matrix m = LocalMatrix(k)) HavaianaArt.DrawGhost(g, m, (int)(95 * s * (1f - j / 4f)));
            }

            float[] along = { HavaianaArt.ToeX - 3, HavaianaArt.ToeX - 36, HavaianaArt.ToeX - 70 };
            const int span = 14;
            for (int pass = 0; pass < 2; pass++)
                for (int li = 0; li < along.Length; li++)
                    for (int k = Math.Max(1, last - span + 1); k <= last; k++)
                    {
                        float s = Clamp01((speed[k] / maxSpeed - 0.2f) / 0.5f) * fadeAfter;
                        if (s < 0.02f) continue;
                        float wgt = (1f - (last - k) / (float)span) * (li == 0 ? 1f : 0.7f);
                        PointF a = ToAnim(k - 1, along[li], 0), b = ToAnim(k, along[li], 0);
                        Color c = pass == 0 ? Color.FromArgb((int)(150 * s * wgt), 110, 70, 35)
                                            : Color.FromArgb((int)(230 * s * wgt), 255, 246, 225);
                        using (Pen p = RoundPen(c, pass == 0 ? 1.6f + 3.6f * wgt : 0.6f + 1.7f * wgt)) g.DrawLine(p, a, b);
                    }
        }
    }

    // -----------------------------------------------------------------
    //  Desenho da havaiana de pau (vista de cima) e dos efeitos da pancada.
    //  Coordenadas do chinelo: x do calcanhar (0) até a ponta (150),
    //  y atravessado (negativo = lado do dedão).
    // -----------------------------------------------------------------
    static class HavaianaArt
    {
        public const float GripX = 21f, HitX = 108f, ToeX = 148f;

        static readonly PointF[] Outline = {
            new PointF(0, 0), new PointF(4, -14), new PointF(16, -21), new PointF(38, -20.5f),
            new PointF(60, -17.5f), new PointF(84, -22.5f), new PointF(110, -28), new PointF(133, -26.5f),
            new PointF(146, -17), new PointF(150, -5), new PointF(147.5f, 8), new PointF(139, 19.5f),
            new PointF(123, 27), new PointF(97, 26), new PointF(68, 21.5f), new PointF(40, 20.5f),
            new PointF(17, 20), new PointF(4, 13.5f) };
        static readonly PointF Post = new PointF(121, -7);
        static readonly PointF StrapIn = new PointF(76, -20.5f), StrapOut = new PointF(80, 22.5f);
        static readonly float[] Jitter = MakeJitter(64);
        static GraphicsPath solePath;

        static float[] MakeJitter(int count)
        {
            Random r = new Random(5);
            float[] j = new float[count];
            for (int i = 0; i < count; i++) j[i] = (float)r.NextDouble();
            return j;
        }

        static GraphicsPath Sole()
        {
            if (solePath == null)
            {
                GraphicsPath p = new GraphicsPath();
                p.AddClosedCurve(Outline, 0.55f);
                solePath = p;
            }
            return solePath;
        }

        // pontos que cobrem o chinelo e a mão (para calcular o tamanho da janela)
        public static PointF[] BoundsProbe()
        {
            List<PointF> pts = new List<PointF>();
            foreach (PointF p in Outline) pts.Add(new PointF(p.X + Math.Sign(p.X - 75) * 3, p.Y + Math.Sign(p.Y) * 3));
            pts.Add(new PointF(0, -31)); pts.Add(new PointF(44, -31));
            pts.Add(new PointF(0, 30)); pts.Add(new PointF(44, 30));
            return pts.ToArray();
        }

        static Pen RoundPen(Color c, float width)
        {
            Pen p = new Pen(c, width);
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            return p;
        }

        // icon = versão simplificada para o ícone (sem veios e sem mão, traços mais grossos)
        public static void Draw(Graphics g, Matrix local, bool icon, float thickness)
        {
            GraphicsPath sole = Sole();
            float boost = icon ? 1.7f : 1f;

            // espessura da madeira: a mesma sola deslocada "para baixo" na tela
            GraphicsState st = g.Save();
            g.TranslateTransform(0, thickness);
            g.MultiplyTransform(local);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 116, 68, 30))) g.FillPath(b, sole);
            using (Pen p = RoundPen(Color.FromArgb(255, 46, 24, 8), 2f * boost)) g.DrawPath(p, sole);
            g.Restore(st);

            st = g.Save();
            g.MultiplyTransform(local);
            using (LinearGradientBrush br = new LinearGradientBrush(new PointF(0, -30), new PointF(0, 30),
                Color.FromArgb(255, 232, 184, 122), Color.FromArgb(255, 198, 138, 76)))
                g.FillPath(br, sole);

            if (!icon)
            {
                GraphicsState cs = g.Save();
                g.SetClip(sole, CombineMode.Intersect);
                // marca de uso (onde o pé pisa)
                using (SolidBrush b = new SolidBrush(Color.FromArgb(30, 100, 52, 18)))
                {
                    g.FillEllipse(b, 10, -15, 36, 30);
                    g.FillEllipse(b, 94, -23, 40, 44);
                }
                // veios da madeira
                using (Pen p = new Pen(Color.FromArgb(95, 140, 82, 34), 1.1f))
                {
                    for (int i = 0; i < 8; i++)
                    {
                        float y0 = -26 + i * 7.3f;
                        PointF[] line = new PointF[16];
                        for (int j = 0; j < line.Length; j++)
                        {
                            float x = -4 + j * 10.5f;
                            line[j] = new PointF(x, y0 + 1.7f * (float)Math.Sin(x * 0.06 + i * 1.7) + 0.8f * (float)Math.Sin(x * 0.17 + i));
                        }
                        g.DrawCurve(p, line);
                    }
                }
                // nó da madeira
                using (Pen p = new Pen(Color.FromArgb(120, 128, 72, 28), 1.2f))
                {
                    g.DrawEllipse(p, 46, 4, 15, 6.5f);
                    g.DrawEllipse(p, 49.5f, 5.6f, 8, 3.2f);
                }
                g.Restore(cs);
            }
            using (Pen p = RoundPen(Color.FromArgb(255, 62, 33, 12), 2f * boost)) g.DrawPath(p, sole);

            DrawStrap(g, icon, boost);
            if (!icon) DrawHand(g);
            g.Restore(st);
        }

        // tiras em "V" e o pino entre os dedos
        static void DrawStrap(Graphics g, bool icon, float boost)
        {
            using (GraphicsPath strap = new GraphicsPath())
            {
                strap.AddBezier(StrapIn, new PointF(93, -22), new PointF(110, -15), Post);
                strap.StartFigure();
                strap.AddBezier(StrapOut, new PointF(95, 22), new PointF(111, 11), Post);

                if (!icon)
                {
                    GraphicsState st = g.Save();
                    g.TranslateTransform(2.5f, 3f);
                    using (Pen p = RoundPen(Color.FromArgb(80, 50, 24, 6), 8.5f)) g.DrawPath(p, strap);
                    g.Restore(st);
                }
                using (Pen p = RoundPen(Color.FromArgb(255, 12, 34, 86), 9.2f * boost)) g.DrawPath(p, strap);
                using (Pen p = RoundPen(Color.FromArgb(255, 34, 102, 214), 6.6f * boost)) g.DrawPath(p, strap);
                if (!icon)
                {
                    GraphicsState st = g.Save();
                    g.TranslateTransform(-0.8f, -1.2f);
                    using (Pen p = RoundPen(Color.FromArgb(190, 150, 196, 255), 1.8f)) g.DrawPath(p, strap);
                    g.Restore(st);
                }
            }
            float r = 5.2f * (icon ? 1.3f : 1f);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 26, 78, 176))) g.FillEllipse(b, Post.X - r, Post.Y - r, 2 * r, 2 * r);
            using (Pen p = new Pen(Color.FromArgb(255, 12, 34, 86), 1.6f * boost)) g.DrawEllipse(p, Post.X - r, Post.Y - r, 2 * r, 2 * r);
            if (!icon)
                using (SolidBrush b = new SolidBrush(Color.FromArgb(200, 170, 210, 255))) g.FillEllipse(b, Post.X - 2.6f, Post.Y - 3.2f, 2.6f, 2.2f);
        }

        // mão fechada no calcanhar (quatro dedos por cima da sola)
        static void DrawHand(Graphics g)
        {
            Color edge = Color.FromArgb(255, 112, 62, 34), skin = Color.FromArgb(255, 240, 190, 148);
            Color shade = Color.FromArgb(255, 222, 160, 118);
            float[] tops = { -24.5f, -27f, -26.5f, -24f };
            float[] bottoms = { 21.5f, 24.5f, 24.5f, 22f };
            for (int i = 0; i < 4; i++)
            {
                float x = 5.5f + i * 10f;
                using (Pen p = RoundPen(edge, 11.6f)) g.DrawLine(p, x, tops[i], x, bottoms[i]);
            }
            for (int i = 0; i < 4; i++)
            {
                float x = 5.5f + i * 10f;
                using (Pen p = RoundPen(skin, 9f)) g.DrawLine(p, x, tops[i], x, bottoms[i]);
                using (Pen p = RoundPen(shade, 3.2f)) g.DrawLine(p, x + 2.2f, tops[i] + 3, x + 2.2f, bottoms[i] - 2);
                using (Pen p = new Pen(Color.FromArgb(150, 150, 90, 55), 1f))
                {   // dobras dos dedos
                    g.DrawLine(p, x - 2.8f, -9, x + 2.8f, -9);
                    g.DrawLine(p, x - 2.8f, 8, x + 2.8f, 8);
                }
            }
        }

        public static void DrawGhost(Graphics g, Matrix local, int alpha)
        {
            if (alpha <= 2) return;
            GraphicsState st = g.Save();
            g.MultiplyTransform(local);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(Math.Min(255, alpha), 206, 156, 98))) g.FillPath(b, Sole());
            g.Restore(st);
        }

        // símbolo de raiva de desenho animado: quatro cantos curvos apontando para o centro
        public static void DrawAnger(Graphics g, float cx, float cy, float size, float alpha)
        {
            int a = (int)(255 * Math.Max(0f, Math.Min(1f, alpha)));
            for (int pass = 0; pass < 2; pass++)
            {
                using (Pen p = RoundPen(pass == 0 ? Color.FromArgb(a, 255, 255, 255) : Color.FromArgb(a, 220, 28, 28),
                    pass == 0 ? size * 0.34f : size * 0.19f))
                {
                    for (int q = 0; q < 4; q++)
                    {
                        float sx = q == 0 || q == 3 ? 1f : -1f, sy = q < 2 ? 1f : -1f;
                        g.DrawBezier(p,
                            cx + sx * 0.28f * size, cy + sy * 1.15f * size,
                            cx + sx * 0.28f * size, cy + sy * 0.42f * size,
                            cx + sx * 0.42f * size, cy + sy * 0.28f * size,
                            cx + sx * 1.15f * size, cy + sy * 0.28f * size);
                    }
                }
            }
        }

        // estrela recortada (estilo gibi) atrás do chinelo, em pixels de tela
        public static void DrawImpactBack(Graphics g, float age, float cx, float cy, float s)
        {
            const float life = 0.34f;
            float u = age / life;
            if (u >= 1f) return;
            float grow = Renderer.EaseOutBack(Math.Min(1f, u / 0.22f));
            float inv = 1f - u;
            float alpha = (float)Math.Pow(inv, 0.6);
            const int n = 13;
            for (int layer = 0; layer < 2; layer++)
            {
                float R = (layer == 0 ? 34f + 64f * grow : 22f + 40f * grow) * s;
                PointF[] pts = new PointF[n * 2];
                for (int i = 0; i < n * 2; i++)
                {
                    double a = (i * 180.0 / n + (Jitter[i] - 0.5f) * 10 + layer * 7) * Math.PI / 180;
                    float r = i % 2 == 0 ? R * (0.82f + 0.32f * Jitter[i + 26]) : R * 0.52f;
                    pts[i] = new PointF(cx + (float)Math.Cos(a) * r, cy + (float)Math.Sin(a) * r);
                }
                Color fill = layer == 0 ? Color.FromArgb((int)(235 * alpha), 255, 214, 48) : Color.FromArgb((int)(245 * alpha), 255, 252, 230);
                using (SolidBrush b = new SolidBrush(fill)) g.FillPolygon(b, pts);
                if (layer == 0)
                    using (Pen p = new Pen(Color.FromArgb((int)(230 * alpha), 226, 98, 10), 3.2f * s)) { p.LineJoin = LineJoin.Round; g.DrawPolygon(p, pts); }
            }

            // riscos de impacto saindo da estrela
            float v = age / 0.3f;
            if (v < 1f)
            {
                float e = 1f - (float)Math.Pow(1f - v, 3);
                float fade = 1f - v;
                for (int pass = 0; pass < 2; pass++)
                    for (int i = 0; i < 10; i++)
                    {
                        double ang = (i * 36 + 18 + (Jitter[i + 40] - 0.5f) * 14) * Math.PI / 180;
                        float r1 = (50f + 36f * e) * s, r2 = (66f + (52f + 20f * Jitter[i + 50]) * e) * s;
                        float ca = (float)Math.Cos(ang), sa = (float)Math.Sin(ang);
                        float w = (0.8f + 3f * fade) * s;
                        Color c = pass == 0 ? Color.FromArgb((int)(210 * fade), 120, 50, 10) : Color.FromArgb((int)(255 * fade), 255, 240, 190);
                        using (Pen p = RoundPen(c, pass == 0 ? w + 2.2f * s : w))
                            g.DrawLine(p, cx + ca * r1, cy + sa * r1, cx + ca * r2, cy + sa * r2);
                    }
            }
        }

        // lascas, estrelinhas e o "PLAFT!" por cima de tudo
        public static void DrawImpactFront(Graphics g, float age, float cx, float cy, float s, bool mirror)
        {
            float u = age / 0.3f;
            if (u < 1f)
            {
                float e = 1f - (float)Math.Pow(1f - u, 3);
                float inv = 1f - u;
                // lascas de madeira voando
                using (SolidBrush b = new SolidBrush(Color.FromArgb((int)(240 * inv), 170, 110, 52)))
                using (Pen p = new Pen(Color.FromArgb((int)(240 * inv), 70, 38, 12), 1f * s))
                {
                    for (int i = 0; i < 7; i++)
                    {
                        double ang = (-160 + i * 23 + (Jitter[i + 10] - 0.5f) * 16) * Math.PI / 180;
                        float dist = (26f + (55f + 30f * Jitter[i + 20]) * e) * s;
                        float x = cx + (float)Math.Cos(ang) * dist, y = cy + (float)Math.Sin(ang) * dist + 60f * s * u * u;
                        float rot = (float)(ang * 180 / Math.PI) + 400f * u * (Jitter[i + 30] - 0.5f);
                        GraphicsState st = g.Save();
                        g.TranslateTransform(x, y);
                        g.RotateTransform(rot);
                        RectangleF chip = new RectangleF(-4.5f * s, -1.5f * s, 9f * s, 3f * s);
                        g.FillRectangle(b, chip);
                        g.DrawRectangle(p, chip.X, chip.Y, chip.Width, chip.Height);
                        g.Restore(st);
                    }
                }
            }

            // estrelinhas girando (ficou tonto)
            if (age > 0.06f && age < 0.95f)
            {
                float v = (age - 0.06f) / 0.89f;
                float a = v < 0.7f ? Math.Min(1f, (age - 0.06f) / 0.08f) : 1f - (v - 0.7f) / 0.3f;
                for (int i = 0; i < 3; i++)
                {
                    double phi = 2 * Math.PI * (i / 3.0 + age * 1.6);
                    float ox = cx + (float)Math.Cos(phi) * 36f * s;
                    float oy = cy - (8f + 14f * v) * s + (float)Math.Sin(phi) * 11f * s;
                    DrawStar(g, ox, oy, 10.5f * s, (float)(phi * 57.3), a);
                }
            }

            float tv = age / 0.65f;
            if (tv < 1f)
            {
                float pop = tv < 0.18f ? Renderer.EaseOutBack(tv / 0.18f) : 1f;
                float alpha = tv < 0.6f ? 1f : 1f - (tv - 0.6f) / 0.4f;
                float pxs = 38f * s * pop;
                if (pxs >= 2f)
                {
                    float tx = cx + (mirror ? -34f : 34f) * s;
                    float ty = cy - (70f + 18f * tv) * s;
                    Renderer.DrawText(g, HavaianaAnimation.HitText, tx, ty, pxs, mirror ? 9f : -9f, alpha, s);
                }
            }
        }

        static void DrawStar(Graphics g, float cx, float cy, float r, float rotDeg, float alpha)
        {
            int a = (int)(255 * Math.Max(0f, Math.Min(1f, alpha)));
            if (a <= 2) return;
            PointF[] pts = new PointF[10];
            for (int i = 0; i < 10; i++)
            {
                double ang = (rotDeg + i * 36 - 90) * Math.PI / 180;
                float rr = i % 2 == 0 ? r : r * 0.45f;
                pts[i] = new PointF(cx + (float)Math.Cos(ang) * rr, cy + (float)Math.Sin(ang) * rr);
            }
            using (SolidBrush b = new SolidBrush(Color.FromArgb(a, 255, 222, 40))) g.FillPolygon(b, pts);
            using (Pen p = new Pen(Color.FromArgb(a, 200, 96, 8), Math.Max(1f, r * 0.2f))) { p.LineJoin = LineJoin.Round; g.DrawPolygon(p, pts); }
        }
    }

    // -----------------------------------------------------------------
    //  Janela transparente por cima de tudo (não pega cliques)
    // -----------------------------------------------------------------
    sealed class OverlayForm : Form
    {
        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Text = "Chicote";
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW |
                              Native.WS_EX_TOPMOST | Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { m.Result = new IntPtr(-1); return; } // WM_NCHITTEST -> HTTRANSPARENT
            base.WndProc(ref m);
        }
    }

    sealed class LayeredBuffer : IDisposable
    {
        public readonly int Width, Height;
        public readonly IntPtr Hdc;
        public readonly Bitmap Bitmap;
        readonly IntPtr hBitmap, oldBitmap;

        public LayeredBuffer(int width, int height)
        {
            Width = width; Height = height;
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            Hdc = Native.CreateCompatibleDC(screen);
            Native.ReleaseDC(IntPtr.Zero, screen);

            Native.BITMAPINFOHEADER bi = new Native.BITMAPINFOHEADER();
            bi.biSize = (uint)Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
            bi.biWidth = width;
            bi.biHeight = -height; // de cima para baixo
            bi.biPlanes = 1;
            bi.biBitCount = 32;
            IntPtr bits;
            hBitmap = Native.CreateDIBSection(Hdc, ref bi, 0, out bits, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero) throw new InvalidOperationException("CreateDIBSection falhou");
            oldBitmap = Native.SelectObject(Hdc, hBitmap);
            Bitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, bits);
        }

        public void Dispose()
        {
            Bitmap.Dispose();
            Native.SelectObject(Hdc, oldBitmap);
            Native.DeleteObject(hBitmap);
            Native.DeleteDC(Hdc);
        }
    }

    // -----------------------------------------------------------------
    //  Toca a animação na tela
    // -----------------------------------------------------------------
    sealed class WhipPlayer : IDisposable
    {
        public bool SoundEnabled = true;
        public float SizeFactor = 1f;
        public event Action Finished;
        public static string LastError;

        IStrike anim;
        SoundPlayer sound;
        readonly Dictionary<IStrike, SoundPlayer> sounds = new Dictionary<IStrike, SoundPlayer>();
        readonly OverlayForm form;
        readonly System.Windows.Forms.Timer timer;
        readonly Stopwatch clock = new Stopwatch();
        LayeredBuffer buffer;
        float scale = 1f;
        bool mirror, highResTimer;
        int winX, winY, originX, originY;

        public IStrike Animation { get { return anim; } }
        public Rectangle WindowRect
        {
            get { return buffer == null ? Rectangle.Empty : new Rectangle(winX, winY, buffer.Width, buffer.Height); }
        }

        public WhipPlayer(IStrike strike)
        {
            form = new OverlayForm();
            IntPtr forceHandle = form.Handle;
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 5;
            timer.Tick += OnTick;
            SetStrike(strike);
        }

        // troca a arma (chicote / havaiana)
        public void SetStrike(IStrike strike)
        {
            if (strike == anim) return;
            if (timer.Enabled) Stop();
            if (sound != null) { try { sound.Stop(); } catch { } }
            anim = strike;
            if (!sounds.TryGetValue(strike, out sound))
            {
                sound = new SoundPlayer(new MemoryStream(strike.BuildSound()));
                try { sound.Load(); } catch { }
                sounds[strike] = sound;
            }
        }

        public void TriggerAsync(Point screenPoint)
        {
            try { form.BeginInvoke(new Action(delegate { Trigger(screenPoint); })); } catch { }
        }

        public void TriggerAtScreenCenter()
        {
            Rectangle s = Screen.PrimaryScreen.Bounds;
            Trigger(new Point(s.Left + (int)(s.Width * 0.42f), s.Top + (int)(s.Height * 0.58f)));
        }

        // escala (DPI x tamanho escolhido) e lado para onde o chicote estala
        public void ComputeLayout(Point pt, out float sc, out bool mir)
        {
            Rectangle mon = Screen.FromPoint(pt).Bounds;
            sc = Native.GetDpiScale(pt) * SizeFactor;
            RectangleF b = anim.Bounds;
            // vira para o lado em que a animação sai menos da tela
            float overNormal = Math.Max(0, mon.Left - (pt.X + b.Left * sc)) + Math.Max(0, pt.X + b.Right * sc - mon.Right);
            float overMirror = Math.Max(0, mon.Left - (pt.X - b.Right * sc)) + Math.Max(0, pt.X - b.Left * sc - mon.Right);
            mir = overMirror < overNormal;
        }

        // pontos da tela que contam como "acertou" (ponta do chicote / sola da havaiana)
        public PointF[] TipSamples(Point grip, float sc, bool mir, out Point crack)
        {
            float sx = mir ? -sc : sc;
            PointF[] local = anim.HitSamples();
            PointF[] pts = new PointF[local.Length];
            for (int i = 0; i < local.Length; i++)
                pts[i] = new PointF(grip.X + local[i].X * sx, grip.Y + local[i].Y * sc);
            PointF hp = anim.HitPoint;
            crack = new Point((int)Math.Round(grip.X + hp.X * sx), (int)Math.Round(grip.Y + hp.Y * sc));
            return pts;
        }

        public void Trigger(Point pt)
        {
            try
            {
                ComputeLayout(pt, out scale, out mirror);
                RectangleF b = anim.Bounds;

                if (ClaudePoke.Enabled)
                {
                    Point crack;
                    PointF[] tips = TipSamples(pt, scale, mirror, out crack);
                    ClaudePoke.Check(tips, crack, (int)(anim.HitTime * 1000));
                }

                int w = (int)Math.Ceiling(b.Width * scale) + 4;
                int h = (int)Math.Ceiling(b.Height * scale) + 4;
                originX = 2 + (int)Math.Round(mirror ? b.Right * scale : -b.Left * scale);
                originY = 2 + (int)Math.Round(-b.Top * scale);
                winX = pt.X - originX;
                winY = pt.Y - originY;

                if (buffer == null || buffer.Width != w || buffer.Height != h)
                {
                    if (buffer != null) buffer.Dispose();
                    buffer = new LayeredBuffer(w, h);
                }
                if (!highResTimer) { Native.timeBeginPeriod(1); highResTimer = true; }

                clock.Restart();
                Render(0);
                if (!form.Visible) form.Show();
                if (SoundEnabled) { try { sound.Play(); } catch { } }
                timer.Start();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex); LastError = ex.ToString();
                Stop();
            }
        }

        void OnTick(object sender, EventArgs e)
        {
            try
            {
                int f = (int)(clock.Elapsed.TotalSeconds * WhipAnimation.FramesPerSecond);
                if (f >= anim.FrameCount) { Stop(); return; }
                Render(f);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex); LastError = ex.ToString();
                Stop();
            }
        }

        void Render(int f)
        {
            using (Graphics g = Graphics.FromImage(buffer.Bitmap))
            {
                g.Clear(Color.Transparent);
                anim.Draw(g, f, originX, originY, scale, mirror);
            }
            byte alpha = (byte)Math.Round(255 * anim.Opacity(f));
            Native.UpdateLayered(form.Handle, buffer, winX, winY, alpha);
        }

        void Stop()
        {
            timer.Stop();
            if (form.Visible) form.Hide();
            if (highResTimer) { Native.timeEndPeriod(1); highResTimer = false; }
            Action h = Finished;
            if (h != null) h();
        }

        public void Dispose()
        {
            timer.Stop();
            timer.Dispose();
            if (highResTimer) { Native.timeEndPeriod(1); highResTimer = false; }
            form.Dispose();
            if (buffer != null) buffer.Dispose();
            foreach (SoundPlayer s in sounds.Values) s.Dispose();
        }
    }

    // -----------------------------------------------------------------
    //  Ícone (desenhado no código)
    // -----------------------------------------------------------------
    static class IconFactory
    {
        public static void DrawArt(Graphics g, float size)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float k = size / 32f;
            Color edge = Color.FromArgb(235, 250, 238, 215);

            using (GraphicsPath lash = new GraphicsPath())
            {
                lash.AddBezier(12.5f * k, 18.5f * k, 11f * k, 3.5f * k, 27.5f * k, 1.5f * k, 26.5f * k, 13.5f * k);
                using (Pen p = new Pen(edge, 4.4f * k)) { p.StartCap = p.EndCap = LineCap.Round; g.DrawPath(p, lash); }
                using (Pen p = new Pen(Color.FromArgb(255, 168, 100, 44), 2.4f * k)) { p.StartCap = p.EndCap = LineCap.Round; g.DrawPath(p, lash); }
            }
            using (Pen p = new Pen(edge, 7f * k)) { p.StartCap = p.EndCap = LineCap.Round; g.DrawLine(p, 4.5f * k, 28f * k, 12.5f * k, 18.5f * k); }
            using (Pen p = new Pen(Color.FromArgb(255, 78, 44, 18), 4.8f * k)) { p.StartCap = p.EndCap = LineCap.Round; g.DrawLine(p, 4.5f * k, 28f * k, 12.5f * k, 18.5f * k); }

            PointF c = new PointF(26.5f * k, 17f * k);
            using (Pen p = new Pen(Color.FromArgb(255, 245, 130, 0), 1.9f * k))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                for (int i = 0; i < 6; i++)
                {
                    double a = (i * 60 + 30) * Math.PI / 180;
                    float ca = (float)Math.Cos(a), sa = (float)Math.Sin(a);
                    g.DrawLine(p, c.X + ca * 2.2f * k, c.Y + sa * 2.2f * k, c.X + ca * 5.2f * k, c.Y + sa * 5.2f * k);
                }
            }
            using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 255, 214, 40)))
                g.FillEllipse(b, c.X - 1.8f * k, c.Y - 1.8f * k, 3.6f * k, 3.6f * k);
        }

        // havaiana inclinada, descendo, com um estalinho na ponta
        public static void DrawHavaianaArt(Graphics g, float size)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float k = size / 32f;
            using (Matrix m = new Matrix())
            {
                m.Translate(13.5f * k, 16.5f * k);
                m.Rotate(-42f);
                m.Scale(0.2f * k, 0.25f * k);
                m.Translate(-75f, 0f);
                HavaianaArt.Draw(g, m, true, 1.3f * k);
            }
            PointF c = new PointF(27f * k, 8.5f * k);
            using (Pen p = new Pen(Color.FromArgb(255, 245, 130, 0), 1.8f * k))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                for (int i = 0; i < 5; i++)
                {
                    double a = (i * 72 + 10) * Math.PI / 180;
                    float ca = (float)Math.Cos(a), sa = (float)Math.Sin(a);
                    g.DrawLine(p, c.X + ca * 1.8f * k, c.Y + sa * 1.8f * k, c.X + ca * 4.4f * k, c.Y + sa * 4.4f * k);
                }
            }
        }

        public static Bitmap MakeBitmap(int size)
        {
            return MakeBitmap(size, false);
        }

        public static Bitmap MakeBitmap(int size, bool havaiana)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                if (havaiana) DrawHavaianaArt(g, size); else DrawArt(g, size);
            }
            return bmp;
        }

        public static Icon TrayIcon(bool havaiana)
        {
            int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
            using (Bitmap bmp = MakeBitmap(size, havaiana))
                return Icon.FromHandle(bmp.GetHicon());
        }

        // .ico com várias resoluções (BMP nas pequenas, PNG na de 256)
        public static byte[] BuildIco()
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
            List<byte[]> images = new List<byte[]>();
            foreach (int s in sizes)
            {
                using (Bitmap bmp = MakeBitmap(s))
                    images.Add(s >= 256 ? ToPng(bmp) : ToIconDib(bmp));
            }
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    byte d = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
                    w.Write(d); w.Write(d); w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)1); w.Write((short)32);
                    w.Write(images[i].Length); w.Write(offset);
                    offset += images[i].Length;
                }
                foreach (byte[] img in images) w.Write(img);
                w.Flush();
                return ms.ToArray();
            }
        }

        static byte[] ToPng(Bitmap bmp)
        {
            using (MemoryStream ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }
        }

        static byte[] ToIconDib(Bitmap bmp)
        {
            int s = bmp.Width;
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, s, s), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            byte[] px = new byte[s * s * 4];
            for (int y = 0; y < s; y++)
                Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + y * data.Stride), px, y * s * 4, s * 4);
            bmp.UnlockBits(data);

            int maskRow = ((s + 31) / 32) * 4;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
                w.Write(0); w.Write(s * s * 4 + maskRow * s); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                for (int y = s - 1; y >= 0; y--) w.Write(px, y * s * 4, s * 4);
                for (int y = s - 1; y >= 0; y--)
                {
                    byte[] row = new byte[maskRow];
                    for (int x = 0; x < s; x++)
                        if (px[(y * s + x) * 4 + 3] < 128) row[x / 8] |= (byte)(0x80 >> (x % 8));
                    w.Write(row);
                }
                w.Flush();
                return ms.ToArray();
            }
        }
    }

    // -----------------------------------------------------------------
    //  Ferramentas de teste (linha de comando, só para desenvolvimento)
    // -----------------------------------------------------------------
    static class DevTools
    {
        public static IStrike StrikeByName(string name)
        {
            if (name == "havaiana") return HavaianaAnimation.Build();
            return WhipAnimation.Build();
        }

        // --render <pasta> havaiana: quadros, folha de contato e som da havaiana
        public static void RenderHavaiana(string dir)
        {
            Directory.CreateDirectory(dir);
            Stopwatch sw = Stopwatch.StartNew();
            HavaianaAnimation a = HavaianaAnimation.Build();
            long buildMs = sw.ElapsedMilliseconds;
            byte[] wav = a.BuildSound();
            File.WriteAllBytes(Path.Combine(dir, "havaiana.wav"), wav);
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat("build={0}ms source={1}\r\n", buildMs, HavaianaAnimation.SoundSource);
            sb.AppendFormat("frames={0} duration={1:F3}s hitFrame={2} hitTime={3:F3}s\r\n",
                a.FrameCount, a.FrameCount / WhipAnimation.FramesPerSecond, a.HitFrame, a.HitTime);
            sb.AppendFormat("bounds=({0:F0},{1:F0}) {2:F0}x{3:F0}\r\n", a.Bounds.Left, a.Bounds.Top, a.Bounds.Width, a.Bounds.Height);
            using (LayeredBuffer buf = new LayeredBuffer((int)a.Bounds.Width + 4, (int)a.Bounds.Height + 4))
            {
                Stopwatch rs = Stopwatch.StartNew();
                for (int f = 0; f < a.FrameCount; f += 2)
                    using (Graphics g = Graphics.FromImage(buf.Bitmap))
                    {
                        g.Clear(Color.Transparent);
                        a.Draw(g, f, -a.Bounds.Left + 2, -a.Bounds.Top + 2, 1f, false);
                    }
                sb.AppendFormat("render avg={0:F2}ms/frame\r\n", rs.Elapsed.TotalMilliseconds / ((a.FrameCount + 1) / 2));
            }
            File.WriteAllText(Path.Combine(dir, "summary.txt"), sb.ToString());

            // folha de contato: só a parte que interessa (fim da espera em diante)
            int from = Math.Max(0, a.HitFrame - 60);
            SaveSheet(a, Path.Combine(dir, "sheet.png"), 5, 0.4f, from);
            SaveSheet(a, Path.Combine(dir, "sheet_start.png"), 6, 0.4f, 0, 48);
            int[] picks = { 20, a.HitFrame / 2, a.HitFrame - 20, a.HitFrame - 8, a.HitFrame - 3, a.HitFrame, a.HitFrame + 6, a.HitFrame + 30, a.HitFrame + 90 };
            foreach (int f in picks)
                if (f >= 0 && f < a.FrameCount)
                    SaveFrame(a, f, Path.Combine(dir, string.Format("frame_{0:D3}.png", f)));
            SaveWaveform(wav, a, Path.Combine(dir, "wave.png"));
            using (Bitmap prev = new Bitmap(420, 140))
            using (Graphics g = Graphics.FromImage(prev))
            {
                g.Clear(Color.White);
                using (SolidBrush dark = new SolidBrush(Color.FromArgb(32, 32, 36))) g.FillRectangle(dark, 0, 70, 420, 70);
                int[] sz = { 16, 24, 32, 48 };
                int x = 10;
                foreach (int s in sz)
                {
                    using (Bitmap ib = IconFactory.MakeBitmap(s, true)) { g.DrawImageUnscaled(ib, x, 35 - s / 2); g.DrawImageUnscaled(ib, x, 105 - s / 2); }
                    x += s + 20;
                }
                using (Bitmap big = IconFactory.MakeBitmap(128, true)) g.DrawImage(big, x, 6, 128, 128);
                prev.Save(Path.Combine(dir, "icon_preview.png"), ImageFormat.Png);
            }
        }

        // --render <pasta>: salva quadros, folha de contato, som e ícone
        public static void Render(string dir)
        {
            Directory.CreateDirectory(dir);
            Stopwatch sw = Stopwatch.StartNew();
            WhipAnimation a = WhipAnimation.Build();
            long buildMs = sw.ElapsedMilliseconds;
            byte[] wav = CrackSound.Build(a);
            long soundMs = sw.ElapsedMilliseconds - buildMs;
            File.WriteAllBytes(Path.Combine(dir, "chicote.wav"), wav);

            StringBuilder sb = new StringBuilder();
            sb.AppendFormat("build={0}ms sound={1}ms source={2}\r\n", buildMs, soundMs, CrackSound.Source);
            sb.AppendFormat("frames={0} duration={1:F3}s crackFrame={2} crackTime={3:F3}s maxTip={4:F0}px/s\r\n",
                a.Frames.Count, a.Duration, a.CrackFrame, a.CrackTime, a.MaxTipSpeed);
            sb.AppendFormat("crackPoint=({0:F0},{1:F0}) bounds=({2:F0},{3:F0}) {4:F0}x{5:F0}\r\n",
                a.CrackPoint.X, a.CrackPoint.Y, a.Bounds.Left, a.Bounds.Top, a.Bounds.Width, a.Bounds.Height);

            // tempo de desenho por quadro
            using (LayeredBuffer buf = new LayeredBuffer((int)a.Bounds.Width + 4, (int)a.Bounds.Height + 4))
            {
                Stopwatch rs = Stopwatch.StartNew();
                for (int f = 0; f < a.Frames.Count; f += 2)
                    using (Graphics g = Graphics.FromImage(buf.Bitmap))
                    {
                        g.Clear(Color.Transparent);
                        Renderer.DrawFrame(g, a, f, -a.Bounds.Left + 2, -a.Bounds.Top + 2, 1f, false);
                    }
                sb.AppendFormat("render avg={0:F2}ms/frame\r\n", rs.Elapsed.TotalMilliseconds / ((a.Frames.Count + 1) / 2));
            }

            for (int f = 0; f < a.Frames.Count; f += 4)
                sb.AppendFormat("{0,4} t={1:F3} tip={2,6:F0}\r\n", f, f / WhipAnimation.FramesPerSecond, a.TipSpeed[f]);
            File.WriteAllText(Path.Combine(dir, "summary.txt"), sb.ToString());

            SaveSheet(a, Path.Combine(dir, "sheet.png"), 6, 0.3f);
            int[] picks = { a.CrackFrame - 24, a.CrackFrame - 10, a.CrackFrame - 3, a.CrackFrame, a.CrackFrame + 8, a.CrackFrame + 30 };
            foreach (int f in picks)
                if (f >= 0 && f < a.Frames.Count)
                    SaveFrame(a, f, Path.Combine(dir, string.Format("frame_{0:D3}.png", f)));
            SaveWaveform(wav, a, Path.Combine(dir, "wave.png"));

            File.WriteAllBytes(Path.Combine(dir, "chicote.ico"), IconFactory.BuildIco());
            using (Bitmap prev = new Bitmap(420, 140))
            using (Graphics g = Graphics.FromImage(prev))
            {
                g.Clear(Color.White);
                using (SolidBrush dark = new SolidBrush(Color.FromArgb(32, 32, 36))) g.FillRectangle(dark, 0, 70, 420, 70);
                int[] sz = { 16, 24, 32, 48 };
                int x = 10;
                foreach (int s in sz)
                {
                    using (Bitmap ib = IconFactory.MakeBitmap(s)) { g.DrawImageUnscaled(ib, x, 35 - s / 2); g.DrawImageUnscaled(ib, x, 105 - s / 2); }
                    x += s + 20;
                }
                using (Bitmap big = IconFactory.MakeBitmap(128)) g.DrawImage(big, x, 6, 128, 128);
                prev.Save(Path.Combine(dir, "icon_preview.png"), ImageFormat.Png);
            }
        }

        static void SaveSheet(IStrike a, string path, int step, float sc)
        {
            SaveSheet(a, path, step, sc, 0, int.MaxValue);
        }

        static void SaveSheet(IStrike a, string path, int step, float sc, int from)
        {
            SaveSheet(a, path, step, sc, from, int.MaxValue);
        }

        static void SaveSheet(IStrike a, string path, int step, float sc, int from, int count)
        {
            List<int> idx = new List<int>();
            for (int f = from; f < a.FrameCount && idx.Count < count; f += step) idx.Add(f);
            if (a.HitFrame >= from && a.HitFrame < a.FrameCount && count == int.MaxValue && !idx.Contains(a.HitFrame)) { idx.Add(a.HitFrame); idx.Sort(); }
            int cols = 8;
            int rows = (idx.Count + cols - 1) / cols;
            int cw = (int)(a.Bounds.Width * sc) + 4, ch = (int)(a.Bounds.Height * sc) + 18;
            using (Bitmap bmp = new Bitmap(cols * cw, rows * ch))
            using (Graphics g = Graphics.FromImage(bmp))
            using (Font font = new Font("Segoe UI", 8f))
            {
                g.Clear(Color.FromArgb(118, 128, 142));
                for (int i = 0; i < idx.Count; i++)
                {
                    int f = idx[i];
                    int cx = (i % cols) * cw, cy = (i / cols) * ch;
                    GraphicsState st = g.Save();
                    g.SetClip(new Rectangle(cx, cy, cw, ch));
                    if (f == a.HitFrame)
                        using (SolidBrush hb = new SolidBrush(Color.FromArgb(150, 90, 100))) g.FillRectangle(hb, cx, cy, cw, ch);
                    a.Draw(g, f, cx + 2 - a.Bounds.Left * sc, cy + 16 - a.Bounds.Top * sc, sc, false);
                    g.Restore(st);
                    g.DrawString(string.Format("#{0} {1:F2}s a={2:F2}", f, f / WhipAnimation.FramesPerSecond, a.Opacity(f)),
                        font, Brushes.White, cx + 2, cy + 1);
                    g.DrawRectangle(Pens.Black, cx, cy, cw - 1, ch - 1);
                }
                bmp.Save(path, ImageFormat.Png);
            }
        }

        static void SaveFrame(IStrike a, int f, string path)
        {
            int w = (int)a.Bounds.Width + 4, h = (int)a.Bounds.Height + 4;
            using (Bitmap bmp = new Bitmap(w, h * 2))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                using (SolidBrush dark = new SolidBrush(Color.FromArgb(30, 32, 38))) g.FillRectangle(dark, 0, h, w, h);
                a.Draw(g, f, 2 - a.Bounds.Left, 2 - a.Bounds.Top, 1f, false);
                a.Draw(g, f, 2 - a.Bounds.Left, h + 2 - a.Bounds.Top, 1f, false);
                bmp.Save(path, ImageFormat.Png);
            }
        }

        static void SaveWaveform(byte[] wav, IStrike a, string path)
        {
            int samples = (wav.Length - 44) / 2;
            int w = 1200, h = 240;
            using (Bitmap bmp = new Bitmap(w, h))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                for (int x = 0; x < w; x++)
                {
                    int s0 = (int)((long)x * samples / w), s1 = (int)((long)(x + 1) * samples / w);
                    short mn = 0, mx = 0;
                    for (int s = s0; s < s1; s++)
                    {
                        short v = BitConverter.ToInt16(wav, 44 + s * 2);
                        if (v < mn) mn = v;
                        if (v > mx) mx = v;
                    }
                    g.DrawLine(Pens.SteelBlue, x, h / 2 - mx * (h / 2) / 32768, x, h / 2 - mn * (h / 2) / 32768);
                }
                int cx = (int)(a.HitTime * 44100 * w / samples);
                g.DrawLine(Pens.Red, cx, 0, cx, h);
                bmp.Save(path, ImageFormat.Png);
            }
        }

        // --selftest <pasta> [havaiana]: mostra a animação de verdade na tela e fotografa a região
        public static void SelfTest(string dir, string weapon)
        {
            Directory.CreateDirectory(dir);
            WhipPlayer player = new WhipPlayer(StrikeByName(weapon));
            player.SoundEnabled = false;
            player.Finished += delegate { Application.ExitThread(); };

            StringBuilder log = new StringBuilder();
            Stopwatch sw = Stopwatch.StartNew();
            player.Finished += delegate { log.AppendFormat("{0}ms fim\r\n", sw.ElapsedMilliseconds); };

            int crackMs = (int)(player.Animation.HitTime * 1000);
            int[] shotAt = { 250, crackMs + 25, crackMs + 150 };
            int endMs = Math.Max(1500, crackMs + 700);
            int nextShot = 0;
            long startMs = -1;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 5;
            t.Tick += delegate
            {
                try
                {
                    long now = sw.ElapsedMilliseconds;
                    if (startMs < 0)
                    {
                        if (now < 400) return;
                        startMs = now;
                        player.TriggerAtScreenCenter();
                        log.AppendFormat("{0}ms disparo rect={1} visivel\r\n", now, player.WindowRect);
                        return;
                    }
                    long rel = now - startMs;
                    if (nextShot < shotAt.Length && rel >= shotAt[nextShot])
                    {
                        Rectangle r = player.WindowRect;
                        using (Bitmap bmp = new Bitmap(r.Width, r.Height))
                        {
                            using (Graphics g = Graphics.FromImage(bmp))
                                g.CopyFromScreen(r.Left, r.Top, 0, 0, r.Size, CopyPixelOperation.SourceCopy);
                            bmp.Save(Path.Combine(dir, string.Format("screen_{0}.png", nextShot)), ImageFormat.Png);
                        }
                        log.AppendFormat("{0}ms foto {1} (t={2}ms)\r\n", now, nextShot, rel);
                        nextShot++;
                    }
                    if (rel > endMs) { t.Stop(); Application.ExitThread(); }
                }
                catch (Exception ex)
                {
                    log.AppendLine(ex.ToString());
                    t.Stop();
                    Application.ExitThread();
                }
            };
            t.Start();
            Application.Run();
            log.AppendLine("erro do player: " + (WhipPlayer.LastError ?? "nenhum"));
            File.WriteAllText(Path.Combine(dir, "log.txt"), log.ToString());
        }

        // --typetest <saida.txt>: abre uma janelinha própria, traz para frente e digita nela
        // (só digita se a janelinha estiver mesmo na frente)
        public static void TypeTest(string outPath)
        {
            Form f = new Form();
            f.Text = "Chicote - teste de digitação";
            f.StartPosition = FormStartPosition.CenterScreen;
            f.Size = new Size(420, 120);
            TextBox box = new TextBox();
            box.Dock = DockStyle.Top;
            f.Controls.Add(box);
            int enters = 0;
            box.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { enters++; e.SuppressKeyPress = true; } };
            string result = "";
            f.Shown += delegate
            {
                IntPtr h = f.Handle;
                Thread t = new Thread(delegate()
                {
                    Thread.Sleep(200);
                    Native.BringToFront(h);
                    Thread.Sleep(150);
                    if (Native.GetForegroundWindow() != h) { result = "janela de teste não ficou na frente; nada digitado"; }
                    else
                    {
                        f.Invoke(new Action(delegate { box.Focus(); }));
                        Thread.Sleep(50);
                        Native.TypeText(ClaudePoke.Message);
                        Thread.Sleep(50);
                        Native.PressKey(0x0D);
                        Thread.Sleep(300);
                        f.Invoke(new Action(delegate
                        {
                            result = string.Format("texto='{0}' igual={1} enters={2} sizeof(INPUT)={3}",
                                box.Text, box.Text == ClaudePoke.Message, enters, Marshal.SizeOf(typeof(Native.INPUT)));
                        }));
                    }
                    f.BeginInvoke(new Action(delegate { f.Close(); }));
                });
                t.IsBackground = true;
                t.Start();
            };
            Application.Run(f);
            File.WriteAllText(outPath, result, Encoding.UTF8);
        }

        // --update-test <api|github> <saida.txt> [install]: procura atualização (e, com "install",
        // baixa, troca o exe e reabre a versão nova), sem interface
        public static void UpdateTest(string api, string outPath, bool install)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("atual: " + Updater.Pretty(Updater.Current) + " exe=" + Application.ExecutablePath);
            if (api != "github") Updater.ApiOverride = api;
            try
            {
                UpdateInfo u = Updater.Check();
                if (u == null) sb.AppendLine("em dia");
                else
                {
                    sb.AppendLine(string.Format("nova: {0} tag={1} tamanho={2} sha256={3}", Updater.Pretty(u.Version), u.Tag, u.Size, u.Sha256));
                    sb.AppendLine("pagina: " + u.PageUrl);
                    sb.AppendLine("download: " + u.DownloadUrl);
                    if (install)
                    {
                        string exe = Updater.Install(u);
                        sb.AppendLine("trocado: " + exe);
                        Updater.Relaunch(exe);
                        sb.AppendLine("reaberto");
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine("ERRO: " + ex.Message); }
            File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
        }

        // --poke-sim <saida.txt> <atraso_ms> [chord]: repete no campo do Claude o que a bronca faz,
        // SEM apertar Enter, e registra o texto do campo ao longo do tempo. Com "chord", antes clica
        // os dois botões em cima do campo, como o usuário faz. Só roda com o campo vazio e apaga no fim.
        public static void PokeSim(string outPath, int delayMs, string clicks)
        {
            bool chord = clicks == "chord", leftOnly = clicks == "left", rightOnly = clicks == "right";
            if (clicks == "drop") ClaudePoke.TestDropChars = 16;   // a 1ª digitação perde "AAAAH MULEQUE, V"
            StringBuilder log = new StringBuilder();
            Stopwatch sw = Stopwatch.StartNew();
            Action<string> L = delegate(string s) { log.AppendLine(string.Format("{0,5} ms  {1}", sw.ElapsedMilliseconds, s)); };
            string msg = ClaudePoke.Messages[1];
            ClaudePoke.Message = msg;
            Native.POINT saved;
            Native.GetCursorPos(out saved);
            try
            {
                IntPtr root = IntPtr.Zero;
                foreach (Process p in Process.GetProcessesByName("claude"))
                    if (p.MainWindowHandle != IntPtr.Zero) root = p.MainWindowHandle;
                if (root == IntPtr.Zero) { L("app do Claude não encontrado"); return; }
                AutomationElement prompt = null;
                System.Windows.Automation.Condition c = new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.FrameworkIdProperty, "Chrome"));
                foreach (AutomationElement e in AutomationElement.FromHandle(root).FindAll(TreeScope.Descendants, c))
                    if ((e.Current.ClassName ?? "").IndexOf("ProseMirror", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        !e.Current.BoundingRectangle.IsEmpty) prompt = e;
                if (prompt == null) { L("campo de prompt não encontrado"); return; }
                AutomationElement box = prompt;
                Func<string> val = delegate
                {
                    try { return ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).Current.Value; }
                    catch (Exception ex) { return "<erro: " + ex.Message + ">"; }
                };
                string before = val();
                if (before.Trim().Length > 0) { L("o campo não está vazio; não vou mexer"); return; }
                L("campo vazio; foco=" + prompt.Current.HasKeyboardFocus + " janela na frente=" + (Native.GetForegroundWindow() == root));

                if (chord || leftOnly || rightOnly)
                {
                    System.Windows.Rect r = prompt.Current.BoundingRectangle;
                    Native.SetCursorPos((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
                    Thread.Sleep(50);
                    if (!rightOnly) { Native.MouseButton(0x2); Thread.Sleep(40); }   // esquerdo desce
                    if (!leftOnly) { Native.MouseButton(0x8); Thread.Sleep(80); }    // direito desce
                    if (!rightOnly) { Native.MouseButton(0x4); Thread.Sleep(20); }   // esquerdo sobe
                    if (!leftOnly) Native.MouseButton(0x10);                         // direito sobe
                    L("cliquei: " + clicks);
                }
                // espera até o instante do golpe, anotando menus (do Windows ou da página) e o foco
                int lastMenus = -1;
                string lastFocus = null;
                AutomationElement win = AutomationElement.FromHandle(root);
                while (sw.ElapsedMilliseconds < delayMs)
                {
                    List<IntPtr> menus = Native.VisiblePopupMenus();
                    if (menus.Count != lastMenus)
                    {
                        lastMenus = menus.Count;
                        L("menus do Windows abertos: " + menus.Count);
                    }
                    string focus = DescribeFocus();
                    if (focus != lastFocus) { L("foco do teclado: " + focus); lastFocus = focus; }
                    Thread.Sleep(30);
                }
                AutomationElement pageMenu = win.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Menu));
                if (pageMenu != null)
                {
                    StringBuilder items = new StringBuilder();
                    foreach (AutomationElement it in pageMenu.FindAll(TreeScope.Descendants,
                                 new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)))
                        items.Append("[" + it.Current.Name + "] ");
                    L("menu dentro da página: '" + pageMenu.Current.Name + "' itens: " + items);
                }
                else L("nenhum menu dentro da página");
                foreach (IntPtr h in Native.OtherVisibleTopWindows(root))
                {
                    string kind = "";
                    try { kind = AutomationElement.FromHandle(h).Current.ControlType.ProgrammaticName; } catch { }
                    L("outra janela do Claude: " + Native.DescribeWindow(h) + " uia=" + kind);
                }

                // o mesmo código da bronca de verdade, sem o Enter
                Thread.Sleep(90);
                L("Deliver: " + ClaudePoke.Deliver(root, prompt, false, L));
                string last = null;
                long until = sw.ElapsedMilliseconds + 1500;
                while (sw.ElapsedMilliseconds < until)
                {
                    string v = val();
                    if (v != last) { L(string.Format("campo ({0}): \"{1}\"", v.Length, v.Replace("\n", "\\n"))); last = v; }
                    Thread.Sleep(15);
                }
                L("final igual à frase? " + (last != null && last.Trim() == msg));

                // limpa: o campo estava vazio
                try { prompt.SetFocus(); } catch { }
                Thread.Sleep(50);
                Native.PressCombo(0x11, 0x41);   // Ctrl+A (só o texto do campo)
                Thread.Sleep(30);
                Native.PressKey(0x2E);           // Delete
                Thread.Sleep(150);
                L("depois de limpar: \"" + val().Replace("\n", "\\n") + "\"");
            }
            catch (Exception ex) { L("ERRO: " + ex); }
            finally
            {
                Native.SetCursorPos(saved.x, saved.y);
                File.WriteAllText(outPath, log.ToString(), Encoding.UTF8);
            }
        }

        static string DescribeFocus()
        {
            try
            {
                AutomationElement f = AutomationElement.FocusedElement;
                if (f == null) return "(nada)";
                return f.Current.ControlType.ProgrammaticName.Replace("ControlType.", "") + " '" + f.Current.Name + "' class='" + f.Current.ClassName + "'";
            }
            catch (Exception ex) { return "(erro " + ex.GetType().Name + ")"; }
        }

        // --probe <x> <y> <saida.txt>: simula um estalo com a mão em (x,y) e diz o que a ponta
        // acertaria, SEM digitar nada nem mostrar a animação
        public static void Probe(int x, int y, string outPath, string weapon)
        {
            WhipPlayer player = new WhipPlayer(StrikeByName(weapon));
            Point grip = new Point(x, y);
            float sc;
            bool mir;
            player.ComputeLayout(grip, out sc, out mir);
            Point crack;
            PointF[] tips = player.TipSamples(grip, sc, mir, out crack);
            string result = "";
            Stopwatch sw = Stopwatch.StartNew();
            Thread t = new Thread(delegate() { result = ClaudePoke.Run(0, tips, crack, 0, false); });
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            t.Join();
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat("mao=({0},{1}) escala={2:F2} espelhado={3} estalo=({4},{5})\r\n", x, y, sc, mir, crack.X, crack.Y);
            sb.AppendFormat("resultado: {0} ({1} ms)\r\n", result, sw.ElapsedMilliseconds);
            File.WriteAllText(outPath, sb.ToString());
            player.Dispose();
        }
    }

    // -----------------------------------------------------------------
    //  Se a ponta do chicote acertar o campo de prompt do Claude Code,
    //  digita a bronca e aperta Enter.
    // -----------------------------------------------------------------
    static class ClaudePoke
    {
        public static bool Enabled = true;
        // uma bronca por arma: [0] chicote, [1] havaiana de pau
        public static readonly string[] Messages = { "TRABALHA MAIS RÁPIDO!!", "AAAAH MULEQUE, VAI PROGRAMAR DIREITO!!" };
        public static volatile string Message = Messages[0];
        public static int TestDropChars;   // só para teste (--poke-sim ... drop): finge que o começo se perdeu
        public static string LastResult = "";
        static int generation;

        static readonly string[] TerminalProcs =
            { "windowsterminal", "openconsole", "conhost", "cmd", "powershell", "pwsh", "wezterm-gui", "alacritty", "mintty" };

        // chamado no disparo: os pontos por onde a ponta vai passar já são conhecidos
        public static void Check(PointF[] tips, Point crack, int crackDelayMs)
        {
            int gen = Interlocked.Increment(ref generation);
            Thread t = new Thread(delegate()
            {
                try { Run(gen, tips, crack, crackDelayMs, true); }
                catch (Exception ex) { LastResult = "erro: " + ex.Message; Debug.WriteLine(ex); }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        // devolve o que encontrou; com act=true, também digita a mensagem
        public static string Run(int gen, PointF[] tips, Point crack, int crackDelayMs, bool act)
        {
            Stopwatch sw = Stopwatch.StartNew();
            IntPtr root = Native.TopLevelWindowAt(crack);
            if (root == IntPtr.Zero) return LastResult = "nenhuma janela no ponto do estalo";
            string proc = Native.ProcessNameOfWindow(root).ToLowerInvariant();
            string title = Native.WindowTitle(root);
            AutomationElement prompt = null;
            bool terminal = false;

            if (proc == "claude")
            {
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    bool treeReady;
                    prompt = FindPrompt(root, tips, out treeReady);
                    if (prompt != null || treeReady) break;
                    Thread.Sleep(200); // o app liga a acessibilidade na primeira consulta
                }
                if (prompt == null) return LastResult = "janela do Claude, mas a ponta não pegou no campo de prompt";
            }
            else if (Array.IndexOf(TerminalProcs, proc) >= 0 &&
                     (title.IndexOf("claude", StringComparison.OrdinalIgnoreCase) >= 0 || title.StartsWith("✳")))
            {
                terminal = true;
            }
            else return LastResult = "acertou outra coisa (" + proc + ")";

            string found = terminal ? "terminal do Claude Code (" + proc + ")" : "campo de prompt do Claude";
            if (!act) return LastResult = "ACERTOU o " + found;

            // espera o estalo e os botões do mouse serem soltos
            int wait = crackDelayMs - (int)sw.ElapsedMilliseconds;
            if (wait > 0) Thread.Sleep(wait);
            for (int i = 0; i < 150 && Native.AnyMouseButtonPhysicallyDown(); i++) Thread.Sleep(20);
            Thread.Sleep(90);
            if (gen != generation) return LastResult = "cancelado por um estalo mais novo";

            return LastResult = Deliver(root, prompt, true, null) + " (" + found + ")";
        }

        // traz a janela, digita a bronca, confere o campo e aperta Enter (enter=false só nos testes)
        public static string Deliver(IntPtr root, AutomationElement prompt, bool enter, Action<string> log)
        {
            Native.CloseOpenPopupMenu();                // menu padrão do Windows (terminal etc.)
            if (prompt != null) CloseAppMenu(root, log); // menu do próprio app do Claude (nunca no terminal)
            Native.BringToFront(root);
            if (prompt != null) { try { prompt.SetFocus(); } catch { } }
            Thread.Sleep(80);
            if (Native.GetForegroundWindow() != root) return "não consegui trazer a janela para a frente";

            // com o campo vazio dá para conferir o que chegou (e corrigir sem apagar rascunho de ninguém)
            string before = prompt != null ? PromptText(prompt) : null;
            bool canCheck = before != null && before.Trim().Length == 0;
            Native.TypeText(TestDropChars > 0 ? Message.Substring(TestDropChars) : Message);
            TestDropChars = 0;
            string result = "ENVIADO";
            if (canCheck && !WaitForPrompt(prompt, 800))
            {
                if (log != null) log("veio cortado: \"" + Show(PromptText(prompt)) + "\"; digitando de novo");
                CloseAppMenu(root, log);
                try { prompt.SetFocus(); } catch { }
                Thread.Sleep(50);
                bool focused = false;
                try { focused = prompt.Current.HasKeyboardFocus; } catch { }
                if (!focused) return "o campo perdeu o foco; não mandei";
                Native.PressCombo(0x11, 0x41);   // Ctrl+A: seleciona só o texto do campo
                Thread.Sleep(30);
                Native.TypeText(Message);         // substitui o pedaço que entrou
                result = WaitForPrompt(prompt, 800) ? "ENVIADO (redigitado)" : "ENVIADO (não deu para conferir)";
            }
            else if (!canCheck) Thread.Sleep(50);
            if (log != null && prompt != null) log("campo antes do Enter: \"" + Show(PromptText(prompt)) + "\"");
            if (enter) Native.PressKey(0x0D); // Enter
            return result;
        }

        static string Show(string s) { return s == null ? "?" : s.Replace("\n", "\\n"); }

        static string PromptText(AutomationElement prompt)
        {
            try { return ((ValuePattern)prompt.GetCurrentPattern(ValuePattern.Pattern)).Current.Value; }
            catch { return null; }
        }

        // espera o texto digitado aparecer inteiro no campo
        static bool WaitForPrompt(AutomationElement prompt, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (true)
            {
                string v = PromptText(prompt);
                if (v != null && v.Trim() == Message) return true;
                if (sw.ElapsedMilliseconds > timeoutMs) return false;
                Thread.Sleep(25);
            }
        }

        // O menu do botão direito do app do Claude é uma janela à parte, desenhada pelo Chromium (não é um
        // menu padrão do Windows). Enquanto ele está aberto, as teclas vão para ele: as primeiras letras da
        // bronca sumiam. Esc só é apertado se o menu estiver mesmo aberto (no Claude, Esc também interrompe a resposta).
        static void CloseAppMenu(IntPtr root, Action<string> log)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                IntPtr menu = FindAppMenu(root);
                if (menu == IntPtr.Zero) return;
                if (log != null) log("menu do app aberto: apertando Esc");
                Native.PressKey(0x1B);
                for (int i = 0; i < 10 && FindAppMenu(root) == menu; i++) Thread.Sleep(30);
            }
        }

        static IntPtr FindAppMenu(IntPtr root)
        {
            System.Windows.Automation.Condition isMenu = new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Menu),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem));
            // o menu é uma janela "flutuante": sempre no topo, de ferramenta e que não pega o foco
            const int Popup = Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            foreach (IntPtr h in Native.OtherVisibleTopWindows(root))
            {
                if ((Native.ExStyle(h) & Popup) != Popup) continue;
                try { if (AutomationElement.FromHandle(h).FindFirst(TreeScope.Subtree, isMenu) != null) return h; }
                catch { }
            }
            return IntPtr.Zero;
        }

        static AutomationElement FindPrompt(IntPtr root, PointF[] tips, out bool treeReady)
        {
            AutomationElement win = AutomationElement.FromHandle(root);
            System.Windows.Automation.Condition c = new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.FrameworkIdProperty, "Chrome"));
            AutomationElementCollection edits = win.FindAll(TreeScope.Descendants, c);
            treeReady = edits.Count > 0;
            foreach (AutomationElement e in edits)
            {
                string cls = e.Current.ClassName ?? "";
                if (cls.IndexOf("ProseMirror", StringComparison.OrdinalIgnoreCase) < 0) continue;
                System.Windows.Rect r = e.Current.BoundingRectangle;
                if (r.IsEmpty || r.Width < 1) continue;
                // zona de acerto: a linha de texto + a moldura da caixa em volta
                RectangleF zone = new RectangleF((float)r.X - 24, (float)r.Y - 30, (float)r.Width + 48, (float)r.Height + 70);
                foreach (PointF p in tips) if (zone.Contains(p)) return e;
            }
            return null;
        }
    }

    // -----------------------------------------------------------------
    //  Chamadas ao Windows
    // -----------------------------------------------------------------
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; public uint lPrivate; }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT { public uint type; public InputUnion u; }

        [DllImport("user32.dll")] static extern IntPtr GetTopWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);

        // janela de topo visível no ponto (ignorando as nossas e as "fantasmas")
        public static IntPtr TopLevelWindowAt(Point pt)
        {
            uint myPid = (uint)Process.GetCurrentProcess().Id;
            for (IntPtr h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, 2 /* GW_HWNDNEXT */))
            {
                if (!IsWindowVisible(h) || IsIconic(h)) continue;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == myPid) continue;
                int ex = GetWindowLong(h, -20);
                if ((ex & WS_EX_TRANSPARENT) != 0 && (ex & WS_EX_LAYERED) != 0) continue;
                int cloaked = 0;
                try { DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out cloaked, 4); } catch { }
                if (cloaked != 0) continue;
                RECT r;
                bool ok = false;
                try { ok = DwmGetWindowAttribute(h, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out r, 16) == 0; }
                catch { r = new RECT(); }
                if (!ok && !GetWindowRect(h, out r)) continue;
                if (r.Right - r.Left <= 0 || r.Bottom - r.Top <= 0) continue;
                if (pt.X >= r.Left && pt.X < r.Right && pt.Y >= r.Top && pt.Y < r.Bottom) return h;
            }
            return IntPtr.Zero;
        }

        public static string ProcessNameOfWindow(IntPtr hwnd)
        {
            try
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                using (Process p = Process.GetProcessById((int)pid)) return p.ProcessName;
            }
            catch { return ""; }
        }

        public static string WindowTitle(IntPtr hwnd)
        {
            StringBuilder sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static void CloseOpenPopupMenu()
        {
            for (IntPtr m = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "#32768", null); m != IntPtr.Zero;
                 m = FindWindowEx(IntPtr.Zero, m, "#32768", null))
            {
                if (IsWindowVisible(m)) { PressKey(0x1B); Thread.Sleep(60); return; } // Esc só fecha o menu
            }
        }

        public static void BringToFront(IntPtr hwnd)
        {
            if (IsIconic(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
            IntPtr fg = GetForegroundWindow();
            if (fg == hwnd) return;
            MSG msg;
            PeekMessage(out msg, IntPtr.Zero, 0, 0, 0); // garante fila de mensagens nesta thread
            uint pid;
            uint fgThread = GetWindowThreadProcessId(fg, out pid);
            uint me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            if (attached) AttachThreadInput(me, fgThread, false);
        }

        static INPUT Key(ushort vk, ushort scan, uint flags)
        {
            INPUT i = new INPUT();
            i.type = 1; // INPUT_KEYBOARD
            i.u.ki.wVk = vk;
            i.u.ki.wScan = scan;
            i.u.ki.dwFlags = flags;
            return i;
        }

        public static void TypeText(string text)
        {
            INPUT[] inputs = new INPUT[text.Length * 2];
            for (int i = 0; i < text.Length; i++)
            {
                inputs[2 * i] = Key(0, text[i], 0x4 /* UNICODE */);
                inputs[2 * i + 1] = Key(0, text[i], 0x4 | 0x2 /* UNICODE | KEYUP */);
            }
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);

        public static int ExStyle(IntPtr hwnd) { return GetWindowLong(hwnd, -20); }

        public static string ClassOf(IntPtr hwnd)
        {
            StringBuilder sb = new StringBuilder(256);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        // janelas de topo visíveis de um processo, fora a principal (menus do app aparecem aqui)
        public static List<IntPtr> OtherVisibleTopWindows(IntPtr mainWindow)
        {
            List<IntPtr> list = new List<IntPtr>();
            uint pid;
            GetWindowThreadProcessId(mainWindow, out pid);
            for (IntPtr h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, null, null); h != IntPtr.Zero;
                 h = FindWindowEx(IntPtr.Zero, h, null, null))
            {
                uint p;
                GetWindowThreadProcessId(h, out p);
                if (p == pid && h != mainWindow && IsWindowVisible(h)) list.Add(h);
            }
            return list;
        }

        public static string DescribeWindow(IntPtr h)
        {
            RECT r;
            GetWindowRect(h, out r);
            return string.Format("{0} class={1} ex=0x{2:X} rect={3},{4} {5}x{6}", h, ClassOf(h), GetWindowLong(h, -20),
                r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }

        public static List<IntPtr> VisiblePopupMenus()
        {
            List<IntPtr> list = new List<IntPtr>();
            for (IntPtr m = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "#32768", null); m != IntPtr.Zero;
                 m = FindWindowEx(IntPtr.Zero, m, "#32768", null))
                if (IsWindowVisible(m)) list.Add(m);
            return list;
        }

        // botões do mouse simulados (só para teste): 0x2/0x4 esquerdo desce/sobe, 0x8/0x10 direito
        public static void MouseButton(uint flags)
        {
            INPUT i = new INPUT();
            i.type = 0; // INPUT_MOUSE
            i.u.mi.dwFlags = flags;
            SendInput(1, new INPUT[] { i }, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void PressCombo(ushort modifier, ushort vk)
        {
            INPUT[] inputs = {
                Key(modifier, (ushort)MapVirtualKey(modifier, 0), 0), Key(vk, (ushort)MapVirtualKey(vk, 0), 0),
                Key(vk, (ushort)MapVirtualKey(vk, 0), 0x2), Key(modifier, (ushort)MapVirtualKey(modifier, 0), 0x2) };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void PressKey(ushort vk)
        {
            ushort scan = (ushort)MapVirtualKey(vk, 0);
            INPUT[] inputs = { Key(vk, scan, 0), Key(vk, scan, 0x2 /* KEYUP */) };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        public const int WH_MOUSE_LL = 14;
        public const int WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205;
        public const int WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80,
                         WS_EX_TOPMOST = 0x8, WS_EX_NOACTIVATE = 0x08000000;

        public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int x, y; public POINT(int x, int y) { this.x = x; this.y = y; } }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int cx, cy; public SIZE(int cx, int cy) { this.cx = cx; this.cy = cy; } }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter;
            public uint biClrUsed, biClrImportant;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage,
            out IntPtr bits, IntPtr hSection, uint offset);

        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);

        public static bool AnyMouseButtonPhysicallyDown()
        {
            return (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
        }

        public static void EnableDpiAwareness()
        {
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch { }
            try { SetProcessDPIAware(); } catch { }
        }

        public static float GetDpiScale(Point pt)
        {
            try
            {
                IntPtr mon = MonitorFromPoint(new POINT(pt.X, pt.Y), 2);
                uint dx, dy;
                if (GetDpiForMonitor(mon, 0, out dx, out dy) == 0 && dx > 0) return dx / 96f;
            }
            catch { }
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }

        public static void UpdateLayered(IntPtr hwnd, LayeredBuffer buf, int x, int y, byte alpha)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            try
            {
                POINT dst = new POINT(x, y), src = new POINT(0, 0);
                SIZE size = new SIZE(buf.Width, buf.Height);
                BLENDFUNCTION bf = new BLENDFUNCTION();
                bf.BlendOp = 0; bf.BlendFlags = 0; bf.SourceConstantAlpha = alpha; bf.AlphaFormat = 1;
                UpdateLayeredWindow(hwnd, screen, ref dst, ref size, buf.Hdc, ref src, 0, ref bf, 2);
            }
            finally { ReleaseDC(IntPtr.Zero, screen); }
        }
    }
}
