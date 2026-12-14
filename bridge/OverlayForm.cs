using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FsxCoPilotBridge
{
    public class OverlayForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        private const int WM_HOTKEY = 0x0312;
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;
        private const int HOTKEY_ID_F9 = 9001;
        private const uint VK_F9 = 0x78;

        private bool _expanded;
        private string _role = "PM";
        private string _aircraft = "Aguardando FSX...";
        private int _clDone;
        private int _clTotal;
        private readonly HashSet<string> _activeChaos = new HashSet<string>();

        private Panel _headerBar;
        private Label _pillLabel;
        private Button _toggleBtn;
        private Panel _contentPanel;
        private Panel _tabBar;
        private Panel _viewFlight;
        private Panel _viewChecklist;
        private Panel _viewMod;
        private Label _lblRoleStatus;
        private Label _lblAircraft;
        private Label _lblChecklistHeader;
        private FlowLayoutPanel _checklistFlow;
        private readonly Dictionary<string, Button> _modToggleBtns = new Dictionary<string, Button>();

        public event Action OnHandoverClicked;
        public event Action OnResyncClicked;
        public event Action<string> OnChecklistItemClicked;
        public event Action<string, int> OnModActionClicked;

        public OverlayForm(string room, string callsign)
        {
            Text = "FSX CoPilot HUD";
            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(16, 20, 30);
            ForeColor = Color.FromArgb(230, 237, 247);
            Opacity = 0.92;
            Font = new Font("Segoe UI", 8.5f, FontStyle.Regular);

            var area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(Math.Max(16, area.Right - 270), 22);

            BuildUi(room, callsign);
            SetExpanded(false);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { RegisterHotKey(Handle, HOTKEY_ID_F9, 0, VK_F9); } catch { }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            try { UnregisterHotKey(Handle, HOTKEY_ID_F9); } catch { }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID_F9)
            {
                SetExpanded(!_expanded);
                return;
            }
            base.WndProc(ref m);
        }

        private void DragWindow(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
            }
        }

        private Button MakeBtn(string text, Color bg, Color fg, int width, int height, EventHandler onClick)
        {
            var b = new Button
            {
                Text = text,
                BackColor = bg,
                ForeColor = fg,
                FlatStyle = FlatStyle.Flat,
                Width = width,
                Height = height,
                Cursor = Cursors.Hand,
                Margin = new Padding(3)
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(46, 58, 82);
            b.FlatAppearance.BorderSize = 1;
            b.Click += onClick;
            return b;
        }

        private void BuildUi(string room, string callsign)
        {
            // Barra Pilula Superior (sempre visivel e arrastavel)
            _headerBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 32,
                BackColor = Color.FromArgb(22, 29, 44),
                Padding = new Padding(8, 0, 4, 0)
            };
            _headerBar.MouseDown += DragWindow;

            _pillLabel = new Label
            {
                Text = $"CoPilot [{room}] | PM | F9",
                AutoSize = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Color.FromArgb(147, 197, 253),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold)
            };
            _pillLabel.MouseDown += DragWindow;

            _toggleBtn = MakeBtn("+", Color.FromArgb(37, 99, 235), Color.White, 28, 24, (_, __) => SetExpanded(!_expanded));
            _toggleBtn.Dock = DockStyle.Right;

            _headerBar.Controls.Add(_pillLabel);
            _headerBar.Controls.Add(_toggleBtn);
            Controls.Add(_headerBar);

            // Conteudo Expandido
            _contentPanel = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(8),
                BackColor = Color.FromArgb(14, 18, 27)
            };
            Controls.Add(_contentPanel);
            _contentPanel.BringToFront();

            // Abas do Mini HUD
            _tabBar = new Panel { Dock = DockStyle.Top, Height = 30 };
            var btnTabFlight = MakeBtn("Voo", Color.FromArgb(30, 41, 59), Color.White, 92, 26, (_, __) => ShowHudTab("flight"));
            var btnTabCl = MakeBtn("Checklist", Color.FromArgb(30, 41, 59), Color.White, 94, 26, (_, __) => ShowHudTab("checklist"));
            var btnTabMod = MakeBtn("Mod Menu", Color.FromArgb(88, 28, 135), Color.FromArgb(233, 213, 255), 94, 26, (_, __) => ShowHudTab("mod"));
            btnTabFlight.Location = new Point(0, 0);
            btnTabCl.Location = new Point(96, 0);
            btnTabMod.Location = new Point(194, 0);
            _tabBar.Controls.AddRange(new Control[] { btnTabFlight, btnTabCl, btnTabMod });
            _contentPanel.Controls.Add(_tabBar);

            // === VIEW 1: VOO / CONTROLE ===
            _viewFlight = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 0) };
            _lblRoleStatus = new Label
            {
                Text = $"Piloto: {callsign} (PM)",
                Location = new Point(2, 8),
                Size = new Size(284, 20),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(96, 165, 250)
            };
            _lblAircraft = new Label
            {
                Text = _aircraft,
                Location = new Point(2, 30),
                Size = new Size(284, 20),
                ForeColor = Color.FromArgb(148, 163, 184)
            };

            var bHandover = MakeBtn("Passar Manche + Manetes (Your Controls)", Color.FromArgb(16, 185, 129), Color.FromArgb(4, 47, 46), 284, 34, (_, __) => OnHandoverClicked?.Invoke());
            bHandover.Location = new Point(2, 58);

            var bResync = MakeBtn("Ressincronizar Cabine", Color.FromArgb(30, 41, 59), Color.White, 284, 30, (_, __) => OnResyncClicked?.Invoke());
            bResync.Location = new Point(2, 98);

            var bBreak = MakeBtn("BREAK RAPIDO — Cancelar e Reverter", Color.FromArgb(180, 83, 9), Color.FromArgb(254, 243, 199), 284, 34, (_, __) => OnModActionClicked?.Invoke("BREAK_REVERT", 0));
            bBreak.Location = new Point(2, 138);

            var bRescue = MakeBtn("SALVAR VOO AQUI (Nivelar + 163 kt)", Color.FromArgb(22, 101, 52), Color.White, 284, 32, (_, __) => OnModActionClicked?.Invoke("RESCUE_LEVEL", 0));
            bRescue.Location = new Point(2, 178);

            var bCkpt = MakeBtn("Salvar Checkpoint do Voo", Color.FromArgb(30, 41, 59), Color.White, 284, 28, (_, __) => OnModActionClicked?.Invoke("SAVE_CHECKPOINT", 0));
            bCkpt.Location = new Point(2, 216);

            var lblTip = new Label
            {
                Text = "Dica: Pressione F9 a qualquer momento para recolher ou expandir este HUD.",
                Location = new Point(2, 254),
                Size = new Size(284, 36),
                ForeColor = Color.FromArgb(138, 152, 176)
            };

            _viewFlight.Controls.AddRange(new Control[] { _lblRoleStatus, _lblAircraft, bHandover, bResync, bBreak, bRescue, bCkpt, lblTip });

            // === VIEW 2: CHECKLIST ===
            _viewChecklist = new Panel { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(0, 6, 0, 0) };
            _lblChecklistHeader = new Label
            {
                Text = "Checklist (0/0)",
                Dock = DockStyle.Top,
                Height = 22,
                ForeColor = Color.FromArgb(52, 211, 153),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold)
            };
            _checklistFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = Color.FromArgb(11, 14, 20)
            };
            _viewChecklist.Controls.Add(_checklistFlow);
            _viewChecklist.Controls.Add(_lblChecklistHeader);

            // === VIEW 3: MOD MENU ===
            _viewMod = new Panel { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(0, 6, 0, 0) };
            var modFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true
            };

            var bBreakMod = MakeBtn("BREAK RAPIDO / REVERTER CHECKPOINT", Color.FromArgb(180, 83, 9), Color.FromArgb(254, 243, 199), 278, 30, (_, __) => OnModActionClicked?.Invoke("BREAK_REVERT", 0));
            modFlow.Controls.Add(bBreakMod);

            (string label, string cmd, int val, bool isToggle)[] items = {
                ("Turbo +250", "BOOST_SPEED", 250, false),
                ("Mach 2", "BOOST_SPEED", 650, false),
                ("JATO", "JATO_TAKEOFF", 0, false),
                ("Freio 0 kt", "AIR_BRAKE_STOP", 0, false),
                ("Barrel Roll", "BARREL_ROLL", 0, false),
                ("Backflip", "BACKFLIP", 0, false),
                ("Inverter 180", "INVERT_180", 0, false),
                ("Canguru", "KANGAROO_HOP", 0, false),
                ("Telep +15k", "TELEPORT_SKY", 15000, false),
                ("Rajada", "CROSSWIND_GUST", 0, false),
                ("Zero-G", "TOGGLE_ZERO_G", 0, true),
                ("Lunar-G", "TOGGLE_LUNAR_G", 0, true),
                ("Furacao", "TOGGLE_TURBULENCE", 0, true),
                ("Festa Luz", "TOGGLE_DISCO", 0, true),
                ("Foguete", "TOGGLE_AFTERBURNER", 0, true),
                ("Blackout", "BLACKOUT_PRANK", 0, false)
            };

            foreach (var it in items)
            {
                string c = it.cmd;
                int v = it.val;
                var b = MakeBtn(it.label, Color.FromArgb(30, 41, 59), Color.White, 134, 27, (_, __) => OnModActionClicked?.Invoke(c, v));
                if (it.isToggle) _modToggleBtns[c] = b;
                modFlow.Controls.Add(b);
            }

            var bRescueMod = MakeBtn("SALVAR VOO AQUI", Color.FromArgb(16, 185, 129), Color.FromArgb(4, 47, 46), 278, 30, (_, __) => OnModActionClicked?.Invoke("RESCUE_LEVEL", 0));
            modFlow.Controls.Add(bRescueMod);
            _viewMod.Controls.Add(modFlow);

            _contentPanel.Controls.Add(_viewFlight);
            _contentPanel.Controls.Add(_viewChecklist);
            _contentPanel.Controls.Add(_viewMod);
            _viewFlight.BringToFront();
            _tabBar.SendToBack();
        }

        private void ShowHudTab(string name)
        {
            _viewFlight.Visible = name == "flight";
            _viewChecklist.Visible = name == "checklist";
            _viewMod.Visible = name == "mod";
        }

        public void SetExpanded(bool expand)
        {
            _expanded = expand;
            _contentPanel.Visible = expand;
            _toggleBtn.Text = expand ? "-" : "+";
            Size = expand ? new Size(308, 390) : new Size(256, 32);
            RefreshPillText();
        }

        private void RefreshPillText()
        {
            string chaosMark = _activeChaos.Count > 0 ? $" | MOD({_activeChaos.Count})" : "";
            string clMark = _clTotal > 0 ? $" | CL {_clDone}/{_clTotal}" : "";
            _pillLabel.Text = $"CoPilot | {_role}{clMark}{chaosMark} [F9]";
            _pillLabel.ForeColor = _role == "PF" ? Color.FromArgb(52, 211, 153) : Color.FromArgb(147, 197, 253);
        }

        public void UpdateRoomState(string role, string aircraft, List<string> activeChaosKeys)
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke((Action)(() =>
            {
                _role = string.IsNullOrEmpty(role) ? "PM" : role;
                if (!string.IsNullOrEmpty(aircraft)) _aircraft = aircraft;

                _activeChaos.Clear();
                if (activeChaosKeys != null)
                {
                    foreach (var k in activeChaosKeys) _activeChaos.Add(k);
                }

                _lblRoleStatus.Text = _role == "PF"
                    ? "VOANDO (PF) — Manche e Manetes seus"
                    : "COPILOTO (PM) — Sistemas e Checklist livres";
                _lblRoleStatus.ForeColor = _role == "PF" ? Color.FromArgb(52, 211, 153) : Color.FromArgb(96, 165, 250);
                _lblAircraft.Text = _aircraft;

                foreach (var kv in _modToggleBtns)
                {
                    bool on = _activeChaos.Contains(kv.Key);
                    kv.Value.BackColor = on ? Color.FromArgb(126, 34, 206) : Color.FromArgb(30, 41, 59);
                }

                RefreshPillText();
            }));
        }

        public void UpdateChecklist(ChecklistTemplateDto tpl, List<string> checkedIds, int done, int total)
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke((Action)(() =>
            {
                _clDone = done;
                _clTotal = total;
                _lblChecklistHeader.Text = tpl != null ? $"{tpl.Name} ({done}/{total})" : "Sem Checklist";
                RefreshPillText();

                var doneSet = new HashSet<string>(checkedIds ?? new List<string>());
                _checklistFlow.SuspendLayout();
                _checklistFlow.Controls.Clear();

                if (tpl != null && tpl.Phases != null)
                {
                    foreach (var phase in tpl.Phases)
                    {
                        var lblP = new Label
                        {
                            Text = phase.Name,
                            Width = 264,
                            Height = 20,
                            ForeColor = Color.FromArgb(147, 197, 253),
                            Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                            Margin = new Padding(2, 6, 2, 2)
                        };
                        _checklistFlow.Controls.Add(lblP);

                        if (phase.Items == null) continue;
                        foreach (var item in phase.Items)
                        {
                            bool isDone = doneSet.Contains(item.Id);
                            string itemId = item.Id;
                            var btn = MakeBtn(
                                (isDone ? "[OK] " : "[  ] ") + item.Text,
                                isDone ? Color.FromArgb(16, 65, 50) : Color.FromArgb(24, 31, 46),
                                isDone ? Color.FromArgb(110, 231, 183) : Color.FromArgb(226, 232, 240),
                                264,
                                28,
                                (_, __) => OnChecklistItemClicked?.Invoke(itemId)
                            );
                            btn.TextAlign = ContentAlignment.MiddleLeft;
                            btn.Font = new Font("Segoe UI", 7.8f, FontStyle.Regular);
                            _checklistFlow.Controls.Add(btn);
                        }
                    }
                }

                _checklistFlow.ResumeLayout();
            }));
        }
    }
}
