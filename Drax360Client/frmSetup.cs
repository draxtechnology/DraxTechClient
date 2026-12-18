using CryptoModule;
using DraxClient.Panels.Email;
using DraxClient.Panels.RSM;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using static DraxClient.frmTestBox;
using static System.Windows.Forms.DataFormats;

namespace DraxClient
{
    public partial class frmSetup : Form
    {
        const char kpipedelim = '|';

        private ProgressBar progressBarConnection;
        private System.Windows.Forms.Timer timerProgress;
        private System.Windows.Forms.Timer _connectionPollTimer;
        private bool _isConnecting = false;
        private bool _isDisconnecting = false;
        // -1 forces the first poll to apply the UI; 0 = port closed,
        // 1 = port open but no recent panel data, 2 = receiving.
        private int _lastKnownState = -1;
        private bool _pollInProgress;
        // Most-recent "Data Last Received: <ts>" timestamp seen from the
        // service. The progress bar ticks forward every time this changes.
        private string _lastDataTimestamp = "";

        // ── Palette ──────────────────────────────────────────────────────────
        static readonly Color clrBackground = Color.FromArgb(245, 246, 250);
        static readonly Color clrSurface = Color.White;
        static readonly Color clrBorder = Color.FromArgb(220, 223, 230);
        static readonly Color clrAccent = Color.FromArgb(37, 99, 235);   // blue-600
        static readonly Color clrAccentHover = Color.FromArgb(29, 78, 216);
        static readonly Color clrTextPrimary = Color.FromArgb(15, 23, 42);
        static readonly Color clrTextMuted = Color.FromArgb(100, 116, 139);
        static readonly Color clrGreen = Color.FromArgb(22, 163, 74);
        static readonly Color clrRed = Color.FromArgb(220, 38, 38);
        static readonly Color clrAmber = Color.FromArgb(217, 119, 6);

        #region private variables
        private string _panelType = "";
        // Event-only printer feeds (the Autronica ESPA, the ARM): the panel
        // only talks when something happens, so a data-freshness dot would sit
        // amber through every quiet period. These panels hide the dot and show
        // a passive "Last message <timestamp>" label instead (Mike, 2026-08-25:
        // ARM gets the same treatment as the Autronica).
        private bool IsPassiveFeedPanel => _panelType == "AUTESPA" || _panelType == "ARM";

        // What GETCOMMPORTSTATUS is asked about. The TCP panels have no COM
        // port (the combo is hidden, so its text never matched a panel and
        // the Connection tab sat on Disconnected — Kentec, 2026-10-09): the
        // service knows them as GALAXY, AUTOFLAME and TAKTIS1..n, and answers
        // "TAKTIS" for all the Taktis connections together. AUTOFLAME (the
        // Autoflame boiler controller over Modbus) is asked for by name even
        // on RS485: the service's driver is one instance named after the panel.
        private string StatusIdentifier =>
            _panelType == "TAKTIS" || _panelType == "GALAXY" || _panelType == "AUTOFLAME"
                ? _panelType : cbComport.Text;
        #endregion

        public frmSetup()
        {
            InitializeComponent();

            // Stay above AMX overlays once an event lands; matches frmAbout
            // and frmTestBox which both set this in their constructors.
            this.TopMost = true;

            // Initialize after InitializeComponent

            ApplyModernStyling();
            LoadFormData();

        }

        private void TimerProgress_Tick(object sender, EventArgs e)
        {
            // Legacy fake animation. The progress bar is now driven by
            // PollConnectionTick reading the service's "Data Last Received"
            // timestamps — see UpdateProgressBarFromStatus. Left as a no-op
            // until we remove the timer entirely.
        }

        private void OnSerialPortConnected()
        {
            // Marquee starts in UpdateProgressBarFromStatus once we see a
            // "Data Last Received" tick from the service.
            SetMarquee(false);
            _lastDataTimestamp = "";
        }

        private void OnSerialPortDisconnected()
        {
            SetMarquee(false);
            _lastDataTimestamp = "";
        }

        // One 20% block step per fresh "Data Last Received" timestamp (wraps
        // at 100), like the VB heartbeat bar; the bar stands still when the
        // panel goes quiet. SetMarquee(false) leaves it where it is.
        private void SetMarquee(bool on)
        {
            if (on)
            {

                progressBar1.Style = ProgressBarStyle.Blocks;
                if (progressBar1.Value + 20 > 100)
                {
                    progressBar1.Value = 0;
                }
                progressBar1.Value = progressBar1.Value + 20;

                int glNumHeartbeats = Convert.ToInt32(sendcmd("GetPanelHandShake"));
                int glNumMessages = Convert.ToInt32(sendcmd("GetPanelNumMessages"));

                if (!IsPassiveFeedPanel)
                {
                    this.lblComCounterPanel1.Text = "Heart Beats: " + glNumHeartbeats.ToString() + " - Messages: " + glNumMessages;
                }
            }
        }

        // ── Styling ───────────────────────────────────────────────────────────
        private void ApplyModernStyling()
        {
            // Form
            this.Text = "Setup";
            this.BackColor = clrBackground;
            this.Font = new Font("Segoe UI", 9f, FontStyle.Regular);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.Padding = new Padding(0);

            // Tab control
            StyleTabControl(tabPage);

            // Labels – section headers get bold+muted treatment in Paint
            StyleSectionLabels();

            // Inputs
            foreach (Control c in GetAllControls(this))
            {
                if (c is TextBox tb) StyleTextBox(tb);
                if (c is ComboBox cb) StyleComboBox(cb);
                if (c is NumericUpDown nud) StyleNumeric(nud);
                if (c is CheckBox chk) StyleCheckBox(chk);
                if (c is Button btn) StyleButton(btn);
                if (c is Panel pnl && pnl.Tag?.ToString() == "card") StyleCard(pnl);
            }

            // Status label
            StyleStatusLabel(lbStatus);

            // Footer strip
            StyleFooterPanel(pnlFooter);

            // Primary button
            StyleButtonPrimary(btok);
        }

        private void StyleTabControl(TabControl tc)
        {
            tc.DrawMode = TabDrawMode.OwnerDrawFixed;
            tc.SizeMode = TabSizeMode.Fixed;
            tc.ItemSize = new Size(110, 32);
            tc.Appearance = TabAppearance.FlatButtons;
            tc.Padding = new Point(0, 0);
            tc.BackColor = clrBackground;
            tc.DrawItem += TabControl_DrawItem;
            tc.SelectedIndexChanged += (s, e) => tc.Invalidate();
        }

        private void TabControl_DrawItem(object sender, DrawItemEventArgs e)
        {
            TabControl tc = (TabControl)sender;
            bool selected = e.Index == tc.SelectedIndex;
            Rectangle r = tc.GetTabRect(e.Index);

            using (SolidBrush bg = new SolidBrush(selected ? clrSurface : clrBackground))
                e.Graphics.FillRectangle(bg, r);

            if (selected)
            {
                using (Pen accent = new Pen(clrAccent, 2))
                    e.Graphics.DrawLine(accent, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
            }

            Color txtColor = selected ? clrAccent : clrTextMuted;
            using (SolidBrush br = new SolidBrush(txtColor))
            {
                StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                Font f = new Font("Segoe UI", 8.5f, selected ? FontStyle.Bold : FontStyle.Regular);
                e.Graphics.DrawString(tc.TabPages[e.Index].Text, f, br, r, sf);
            }
        }

        private void StyleSectionLabels()
        {
            // Applied per label in designer; here we do a sweep for any Label with Tag="section"
            foreach (Label lbl in GetAllControls(this).OfType<Label>().Where(l => l.Tag?.ToString() == "section"))
            {
                lbl.Font = new Font("Segoe UI", 7.5f, FontStyle.Bold);
                lbl.ForeColor = clrTextMuted;
                lbl.AutoSize = true;
            }
        }

        private void StyleTextBox(TextBox tb)
        {
            tb.BorderStyle = BorderStyle.FixedSingle;
            tb.BackColor = clrSurface;
            tb.ForeColor = clrTextPrimary;
            tb.Font = new Font("Segoe UI", 9f);
            tb.Height = 26;
        }

        private void StyleComboBox(ComboBox cb)
        {
            cb.BackColor = clrSurface;
            cb.ForeColor = clrTextPrimary;
            cb.Font = new Font("Segoe UI", 9f);
            cb.DrawMode = DrawMode.OwnerDrawFixed;
            cb.ItemHeight = 22;
            cb.DrawItem += ComboBox_DrawItem;
        }

        private void ComboBox_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            ComboBox cb = (ComboBox)sender;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            e.DrawBackground();
            Color bg = selected ? Color.FromArgb(219, 234, 254) : clrSurface;
            Color fg = selected ? clrAccent : clrTextPrimary;
            using (SolidBrush br = new SolidBrush(bg))
                e.Graphics.FillRectangle(br, e.Bounds);
            using (SolidBrush tbr = new SolidBrush(fg))
                e.Graphics.DrawString(cb.Items[e.Index].ToString(), cb.Font, tbr,
                    new Rectangle(e.Bounds.X + 4, e.Bounds.Y + 2, e.Bounds.Width, e.Bounds.Height));
            e.DrawFocusRectangle();
        }

        private void StyleNumeric(NumericUpDown nud)
        {
            nud.BorderStyle = BorderStyle.FixedSingle;
            nud.BackColor = clrSurface;
            nud.ForeColor = clrTextPrimary;
            nud.Font = new Font("Segoe UI", 9f);
        }

        private void StyleCheckBox(CheckBox chk)
        {
            chk.FlatStyle = FlatStyle.Flat;
            chk.ForeColor = clrTextPrimary;
            chk.Font = new Font("Segoe UI", 9f);
            chk.FlatAppearance.BorderColor = clrBorder;
        }

        private void StyleButton(Button btn)
        {
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderColor = clrBorder;
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(241, 245, 249);
            btn.BackColor = clrSurface;
            btn.ForeColor = clrTextPrimary;
            btn.Font = new Font("Segoe UI", 9f);
            btn.Cursor = Cursors.Hand;
            btn.Height = 30;
        }

        private void StyleButtonPrimary(Button btn)
        {
            btn.BackColor = clrAccent;
            btn.ForeColor = Color.White;
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderColor = clrAccentHover;
            btn.FlatAppearance.MouseOverBackColor = clrAccentHover;
            btn.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            btn.Cursor = Cursors.Hand;
            btn.Height = 30;
        }

        private void StyleCard(Panel pnl)
        {
            pnl.BackColor = clrSurface;
            pnl.Paint += (s, e) =>
            {
                using (Pen p = new Pen(clrBorder, 1))
                {
                    int r = 6;
                    Rectangle rc = new Rectangle(0, 0, pnl.Width - 1, pnl.Height - 1);
                    using (GraphicsPath gp = RoundedRect(rc, r))
                    {
                        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        e.Graphics.DrawPath(p, gp);
                    }
                }
            };
        }

        private void StyleStatusLabel(Label lbl)
        {
            lbl.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            lbl.AutoSize = true;
        }

        private void StyleFooterPanel(Panel pnl)
        {
            pnl.BackColor = clrSurface;
            pnl.Paint += (s, e) =>
            {
                using (Pen p = new Pen(clrBorder))
                    e.Graphics.DrawLine(p, 0, 0, pnl.Width, 0);
            };
        }

        // ── Status dot helper (drawn on pnlStatusDot) ─────────────────────────
        private void UpdateStatusDot(int state)
        {
            pnlStatusDot.Paint -= PaintDot_Red;
            pnlStatusDot.Paint -= PaintDot_Amber;
            pnlStatusDot.Paint -= PaintDot_Green;
            if (state == 2)
            {
                pnlStatusDot.Paint += PaintDot_Green;
                OnSerialPortConnected();
            }
            else if (state == 1)
            {
                pnlStatusDot.Paint += PaintDot_Amber;
                OnSerialPortDisconnected();
            }
            else
            {
                pnlStatusDot.Paint += PaintDot_Red;
                OnSerialPortDisconnected();
            }
            pnlStatusDot.Invalidate();
        }

        private void PaintDot_Green(object sender, PaintEventArgs e) => PaintDot(e, clrGreen);
        private void PaintDot_Amber(object sender, PaintEventArgs e) => PaintDot(e, clrAmber);
        private void PaintDot_Red(object sender, PaintEventArgs e) => PaintDot(e, clrRed);

        private void PaintDot(PaintEventArgs e, Color c)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush br = new SolidBrush(c))
                e.Graphics.FillEllipse(br, 2, 2, pnlStatusDot.Width - 4, pnlStatusDot.Height - 4);
        }

        // Service replies "CONNECTED" before any data arrives, then switches to
        // "Data Last Received: <timestamp>" once the panel actually starts
        // talking (DraxService.cs:1460-1467). A bare "CONNECTED" — or a stale
        // timestamp — only proves the COM port is OPEN: COM3 exists whenever
        // the USB adaptor is plugged in, panel or no panel, so the dot showed
        // green against a dead link (Mike, 2026-08-06). Green now requires
        // data within kDataFreshSeconds; port-open-but-silent shows amber.
        // 90s covers the slowest heartbeat cadence (60s panels) with margin.
        private const int kDataFreshSeconds = 90;

        private void ApplyConnectionState(int state)
        {
            this.lbStatus.Text = state == 2 ? "Connected"
                               : state == 1 ? "Port open – no panel data"
                               : "Disconnected";
            this.lbStatus.ForeColor = state == 2 ? clrGreen
                                    : state == 1 ? clrAmber
                                    : clrRed;
            UpdateStatusDot(state);
        }

        private static int ConnectionState(string status)
        {
            // 0 = port closed/error, 1 = port open but no recent panel data,
            // 2 = receiving.
            if (string.IsNullOrEmpty(status)) return 0;
            string lower = status.ToLower();
            if (lower.StartsWith("data last received"))
            {
                int colon = status.IndexOf(':');
                string ts = colon >= 0 ? status.Substring(colon + 1).Trim() : "";
                if (DateTime.TryParse(ts, out DateTime last) &&
                    (DateTime.Now - last).TotalSeconds <= kDataFreshSeconds)
                    return 2;
                return 1;
            }
            if (lower.StartsWith("connected")) return 1;
            return 0;
        }

        private async void PollConnectionTick(object sender, EventArgs e)
        {
            if (_pollInProgress) return;
            // Capture the comport name on the UI thread; we can't touch the
            // ComboBox from inside the Task.Run lambda below (WinForms controls
            // are thread-affine to the thread that created them).
            string comport = StatusIdentifier;
            if (string.IsNullOrEmpty(comport)) return;
            _pollInProgress = true;
            try
            {
                string status = await Task.Run(() => sendcmd("GETCOMMPORTSTATUS|" + comport));
                if (IsPassiveFeedPanel)
                {
                    // ESPA and ARM have no connect/disconnect dot — lbStatus instead
                    // shows the timestamp of the last message the panel driver received
                    // on the serial port (DraxService.cs GETCOMMPORTSTATUS ->
                    // ap.lastDataReceived). A closed port still shows red rather than
                    // leaving a stale timestamp up — same misleading-green lesson as
                    // the dot panels (Mike, 2026-08-06).
                    string lower = status?.ToLower() ?? "";
                    if (lower.StartsWith("data last received"))
                    {
                        int colon = status.IndexOf(':');
                        string ts = colon >= 0 ? status.Substring(colon + 1).Trim() : "";
                        if (!string.IsNullOrEmpty(ts))
                        {
                            this.lbStatus.Text = "Last message " + ts;
                            this.lbStatus.ForeColor = clrTextMuted;
                        }
                    }
                    else if (lower.StartsWith("connected"))
                    {
                        this.lbStatus.Text = "Port open – waiting for panel data";
                        this.lbStatus.ForeColor = clrAmber;
                    }
                    else if (lower.StartsWith("disconnected"))
                    {
                        this.lbStatus.Text = "Port closed";
                        this.lbStatus.ForeColor = clrRed;
                    }
                }
                else
                {
                    int state = ConnectionState(status);
                    if (state != _lastKnownState)
                    {
                        _lastKnownState = state;
                        ApplyConnectionState(state);
                    }
                }
                UpdateProgressBarFromStatus(status);
            }
            finally { _pollInProgress = false; }
        }

        // Progress bar steps once per fresh "Data Last Received: <ts>" reply
        // from the service, so it moves while the panel is talking and stands
        // still when it goes quiet. The service's timestamp is seconds-precision,
        // so at the 1-second poll that's at most one step a second. (The
        // previous inertia check stepped only once the timestamp had been
        // unchanged for 10 seconds, so the bar never moved on a healthy link.)
        private void UpdateProgressBarFromStatus(string status)
        {
            if (string.IsNullOrEmpty(status))
            {
                SetMarquee(false);
                _lastDataTimestamp = "";
                return;
            }
            string lower = status.ToLower();
            if (lower.StartsWith("data last received"))
            {
                int colon = status.IndexOf(':');
                string ts = colon >= 0 ? status.Substring(colon + 1).Trim() : "";
                if (!string.IsNullOrEmpty(ts) && ts != _lastDataTimestamp)
                {
                    _lastDataTimestamp = ts;
                    SetMarquee(true);
                }
            }
            else
            {
                // "CONNECTED" with no data yet, "DISCONNECTED", or "ERROR".
                SetMarquee(false);
                _lastDataTimestamp = "";
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_connectionPollTimer != null)
            {
                _connectionPollTimer.Stop();
                _connectionPollTimer.Tick -= PollConnectionTick;
                _connectionPollTimer.Dispose();
                _connectionPollTimer = null;
            }
            base.OnFormClosing(e);
        }

        // ── Data loading (original constructor logic, cleaned up) ─────────────
        private void LoadFormData()
        {
            timerProgress = new System.Windows.Forms.Timer();
            timerProgress.Interval = 1;
            timerProgress.Tick += TimerProgress_Tick;

            tabPage.TabPages.Remove(tprsm);
            tabPage.TabPages.Remove(tpemail);
            tabPage.TabPages.Remove(tpadvanced);
            tabPage.TabPages.Remove(tbGent);
            tabPage.TabPages.Remove(tpInspire);
            tabPage.TabPages.Remove(tbTaktis);
            tabPage.TabPages.Remove(tbGalaxy);
            // COM ports
            for (int i = 1; i <= 10; i++)
                cbComport.Items.Add(new ComboBoxItem { Text = $"COM{i}", Value = i.ToString() });

            _panelType = sendcmd("GetPanelType");
            switch (_panelType)
            {
                case "GENT":
                    tabPage.TabPages.Add(tbGent);
                    break;

                case "ADVANCED":
                    tabPage.TabPages.Add(tpadvanced);
                    break;

                case "INSPIRE":
                    tabPage.TabPages.Add(tpInspire);
                    break;

                case "TAKTIS":
                    tabPage.TabPages.Add(tbTaktis);
                    this.cbBaudRate.Visible = false;
                    this.lbbaud.Visible = false;
                    this.cbComport.Visible = false;
                    this.lbcomm.Visible = false;
                    this.cbDataBits.Visible = false;
                    this.lbdata.Visible = false;
                    this.cbParity.Visible = false;
                    this.lbparity.Visible = false;
                    this.cbStopBits.Visible = false;
                    this.lbstop.Visible = false;
                    this.lbporttext.Visible = false;
                    this.tpserialsettings.Text = "Connection";
                    break;

                case "GALAXY":
                    tabPage.TabPages.Add(tbGalaxy);
                    this.cbBaudRate.Visible = false;
                    this.lbbaud.Visible = false;
                    this.cbComport.Visible = false;
                    this.lbcomm.Visible = false;
                    this.cbDataBits.Visible = false;
                    this.lbdata.Visible = false;
                    this.cbParity.Visible = false;
                    this.lbparity.Visible = false;
                    this.cbStopBits.Visible = false;
                    this.lbstop.Visible = false;
                    this.lbporttext.Visible = false;
                    this.tpserialsettings.Text = "Connection";
                    break;

                case "RSM":
                    tabPage.TabPages.Remove(tpserialsettings);
                    tabPage.TabPages.Add(tprsm);

                    this.tbRSMOffset.Text = sendcmd("SETTINGSGET|SETUP,AmxAddress");

                    string result1 = sendcmd("SETTINGSGET|SETUP,ZoneTexts");
                    this.tbRSMAddZone.Checked = result1 == "1" || result1 == "True";

                    result1 = sendcmd("SETTINGSGET|SETUP,Isolations");
                    this.tbRSMIsolation.Checked = result1 == "1" || result1 == "True";

                    result1 = sendcmd("SETTINGSGET|SETUP,DXCReset");
                    this.tbRSMGlobalReset.Checked = result1 == "1" || result1 == "True";

                    cbNodeTimeout.Items.Add(new ComboBoxItem { Text = "60 seconds", Value = "1" });
                    cbNodeTimeout.Items.Add(new ComboBoxItem { Text = "2 minutes", Value = "2" });
                    cbNodeTimeout.Items.Add(new ComboBoxItem { Text = "3 minutes", Value = "3" });
                    cbNodeTimeout.Items.Add(new ComboBoxItem { Text = "5 minutes", Value = "5" });
                    cbNodeTimeout.Items.Add(new ComboBoxItem { Text = "10 minutes", Value = "10" });
                    cbNodeTimeout.Items.Add(new ComboBoxItem { Text = "20 minutes", Value = "20" });
                    cbNodeTimeout.Items.Add(new ComboBoxItem { Text = "30 minutes", Value = "30" });

                    string rsmresult = sendcmd("SETTINGSGET|SETUP,Timeout");

                    foreach (ComboBoxItem item in cbNodeTimeout.Items)
                    {
                        if (item.Value == rsmresult) { cbNodeTimeout.SelectedItem = item; break; }
                    }

                    break;

                case "EMAIL":
                    tabPage.TabPages.Remove(tpserialsettings);
                    tabPage.TabPages.Add(tpemail);
                    break;

                case "AUTESPA":
                case "ARM":
                    this.progressBar1.Visible = false;
                    this.lbStatus.Text = "Last Message";
                    this.lbStatus.Left = 20;
                    this.pnlStatusDot.Visible = false;
                    this.lblComCounterPanel1.Visible = false;
                    break;
            }

            string result = sendcmd("SETTINGSGET|PANEL1,COMMPORT");
            foreach (ComboBoxItem item in cbComport.Items)
            {
                if (item.Value == result) { cbComport.SelectedItem = item; break; }
            }

            // Offset / panel-type-specific
            switch (_panelType)
            {
                case "ADVANCED":
                    this.tbOffset.Text = sendcmd("SETTINGSGET|SETUP,AMX1OFFSET");
                    break;
                case "EMAIL":
                    load_email_groups();
                    this.tbname.Text = sendcmd("SETTINGSGET|EMAIL,SMTPSERVER");
                    this.tbuser.Text = sendcmd("SETTINGSGET|EMAIL,LOGINNAME");
                    string smtppassword = sendcmd("SETTINGSGET|EMAIL,PASSWORD");
                    this.tbpassword.Text = AesDecryptor.DecryptOpenSSLCtr(smtppassword, "");
                    this.tbport.Text = sendcmd("SETTINGSGET|EMAIL,SMTPPORT");
                    this.tbfrom.Text = sendcmd("SETTINGSGET|EMAIL,FROM");
                    result = sendcmd("SETTINGSGET|EMAIL,SMTPAUTHORISATION");
                    this.cbauthorisation.Checked = result == "1" || result == "True";

                    break;
                case "GENT":
                    this.tbOffset.Text = sendcmd("SETTINGSGET|SETUP,GIAMX1OFFSET");
                    result = sendcmd("SETTINGSGET|SETUP,OutStationFaultsGenFault");
                    this.chkOutStationFaults.Checked = result == "1" || result == "True";

                    result = sendcmd("SETTINGSGET|SETUP,DisplayChkSumFails");
                    this.chkDisplayChkSumFails.Checked = result == "1" || result == "True";

                    result = sendcmd("SETTINGSGET|SETUP,DisablePanelText");
                    this.chkDisablePanelText.Checked = result == "1" || result == "True";

                    result = sendcmd("SETTINGSGET|SETUP,DisplayUnknownEvents");
                    this.chkDisplayUnknown.Checked = result == "1" || result == "True";

                    result = sendcmd("SETTINGSGET|SETUP,EXTENDEDTEXT");
                    this.chkExtendedText.Checked = result == "1" || result == "True";

                    result = sendcmd("SETTINGSGET|SETUP,EXTENDEDTEXTFILEPATH");
                    this.txtFilePath.Text = result;

                    result = sendcmd("SETTINGSGET|SETUP,UseExtendedTextIfOver");
                    this.ExtendedTextifOver.Text = result;

                    result = sendcmd("SETTINGSGET|SETUP,DELIMITER");
                    this.cboDelimiter.SelectedIndex = Convert.ToInt32(result) - 1;

                    break;
                case "MOLREYZX":
                case "MORLEYMAX":
                case "SYNCRO":
                    this.tbOffset.Text = sendcmd("SETTINGSGET|PANEL1,AMX1OFFSET");
                    break;
                case "NOTIFIER":
                case "PEARL":
                case "INSPIRE":
                case "AUTOFLAME":
                    // The service reads SETUP/giAmx1Offset (same key as every C#
                    // driver — Taktis precedent) and the save path below writes
                    // the same key; PANEL1/Amx1Offset was the VB's location.
                    // Loading tbOffset matters: the generic save writes
                    // SETUP/GIAMX1OFFSET from it, so leaving it empty (defaulted
                    // to 0) wiped the site's offset on OK.
                    this.tbOffset.Text = sendcmd("SETTINGSGET|SETUP,GIAMX1OFFSET");
                    break;
                case "RSM":
                    load_rsm();
                    break;
                case "TAKTIS":
                    this.tbOffset.Text = sendcmd("SETTINGSGET|SETUP,AMX1OFFSET");
                    break;
            }

            if (tbOffset.Text == "") tbOffset.Text = "0";

            // Status
            string status = sendcmd("GETCOMMPORTSTATUS|" + StatusIdentifier);
            if (!IsPassiveFeedPanel)
            {
                int state = ConnectionState(status);
                _lastKnownState = state;
                ApplyConnectionState(state);
            }
            // Live polling so cable removal / re-insertion (or the service
            // restarting) shows up without re-opening the form. Service can
            // reply with either "CONNECTED" or "Data Last Received: <ts>" once
            // the panel starts talking — both mean "port open", so the parse
            // accepts both prefixes.
            _connectionPollTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _connectionPollTimer.Tick += PollConnectionTick;
            _connectionPollTimer.Start();

            // Data Bits
            cbDataBits.Items.Add(new ComboBoxItem { Text = "8", Value = "8" });
            cbDataBits.Items.Add(new ComboBoxItem { Text = "7", Value = "7" });
            if (_panelType == "SYNCRO")
            {
                result = sendcmd("SETTINGSGET|SYNCRO,DataBits");
            }
            else
            {
                result = sendcmd("SETTINGSGET|SETUP,DataBits");
            }
            foreach (ComboBoxItem item in cbDataBits.Items)
            {
                if (item.Value == result) { cbDataBits.SelectedItem = item; break; }
            }

            // Baud Raute
            if (_panelType == "NOTIFIER" || _panelType == "INSPIRE")
            {
                cbBaudRate.Items.Add(new ComboBoxItem { Text = "9600", Value = "9600" });
            }
            else
            {
                cbBaudRate.Items.Add(new ComboBoxItem { Text = "300", Value = "300" });
                cbBaudRate.Items.Add(new ComboBoxItem { Text = "600", Value = "600" });
                cbBaudRate.Items.Add(new ComboBoxItem { Text = "1200", Value = "600" });
                cbBaudRate.Items.Add(new ComboBoxItem { Text = "2400", Value = "1200" });
                cbBaudRate.Items.Add(new ComboBoxItem { Text = "4800", Value = "4800" });
                cbBaudRate.Items.Add(new ComboBoxItem { Text = "9600", Value = "9600" });
                cbBaudRate.Items.Add(new ComboBoxItem { Text = "19200", Value = "19200" });
                cbBaudRate.Items.Add(new ComboBoxItem { Text = "38400", Value = "38400" });
            }
            if (_panelType == "SYNCRO")
            {
                result = sendcmd("SETTINGSGET|SYNCRO,BaudRate");
            }
            else
            {
                result = sendcmd("SETTINGSGET|SETUP,BaudRate");
            }
            foreach (ComboBoxItem item in cbBaudRate.Items)
            {
                if (item.Value == result) { cbBaudRate.SelectedItem = item; break; }
            }

            // Parity
            cbParity.Items.Add(new ComboBoxItem { Text = "Even", Value = "Even" });
            cbParity.Items.Add(new ComboBoxItem { Text = "Odd", Value = "Odd" });
            cbParity.Items.Add(new ComboBoxItem { Text = "None", Value = "None" });
            if (_panelType == "SYNCRO")
            {
                result = sendcmd("SETTINGSGET|SYNCRO,PARITY");
            }
            else
            {
                result = sendcmd("SETTINGSGET|SETUP,PARITY");
            }
            foreach (ComboBoxItem item in cbParity.Items)
            {
                if (item.Value.ToLower() == result.ToLower()) { cbParity.SelectedItem = item; break; }
            }

            // Parity
            cbStopBits.Items.Add(new ComboBoxItem { Text = "1", Value = "1" });
            cbStopBits.Items.Add(new ComboBoxItem { Text = "1.5", Value = "1.5" });
            cbStopBits.Items.Add(new ComboBoxItem { Text = "2", Value = "2" });
            if (_panelType == "SYNCRO")
            {
                result = sendcmd("SETTINGSGET|SYNCRO,STOPBITS");
            }
            else
            {
                result = sendcmd("SETTINGSGET|SETUP,STOPBITS");
            }
            foreach (ComboBoxItem item in cbStopBits.Items)
            {
                if (item.Value.ToLower() == result.ToLower()) { cbStopBits.SelectedItem = item; break; }
            }

            // Debug / data-logging checkbox — SETUP/DataLogging is the standard
            // key (the save below writes it for every serial panel); legacy
            // per-panel keys are read only when the standard key is absent, so
            // a deployed ini keeps its setting until the first save migrates it.
            result = sendcmd("SETTINGSGET|SETUP,DataLogging");
            if (string.IsNullOrEmpty(result))
            {
                switch (_panelType)
                {
                    case "ADVANCED":
                        result = sendcmd("SETTINGSGET|MAIN,DesignTime");
                        break;
                    case "SYNCRO":
                        result = sendcmd("SETTINGSGET|SETUP,CreateLog");
                        break;
                    case "EMAIL":
                        result = sendcmd("SETTINGSGET|EMAIL,DATALOGGING");
                        break;
                    case "NOTIFIER":
                    case "PEARL":
                        result = sendcmd("SETTINGSGET|SETUP,DesignTime");
                        break;
                    case "RSM":
                        result = sendcmd("SETTINGSGET|SETUP,Debug");
                        break;
                    case "MORLEYZX":
                        result = sendcmd("SETTINGSGET|SETUP,DebugLog");
                        break;
                }
            }
            this.debug.Checked = result == "1" || result == "True";

            // Advanced-only controls
            if (_panelType == "ADVANCED")
            {
                cboHB1.Minimum = 0; cboHB1.Maximum = 99; cboHB1.Value = 1; cboHB1.Increment = 1;

                this.chkRefreshZonesStart.Checked = sendcmd("SETTINGSGET|SETUP,RefreshZonesStart") == "1";
                this.chkRefreshZonesConfig.Checked = sendcmd("SETTINGSGET|SETUP,RefreshZonesConfig") == "1";
                this.chkDefaultZone.Checked = sendcmd("SETTINGSGET|SETUP,DefaultZoneText") == "1";
                this.chkIgnoreNullZone.Checked = sendcmd("SETTINGSGET|SETUP,IgnoreNullZone") == "1";

                result = sendcmd("SETTINGSGET|SETUP,gbUseSubAddressOffset");
                bool showSub = chkSubAddressOffset.Checked;
                this.SubAddressOffsetNumber.Visible = showSub;
                this.lblSubAddressOffsetNumber.Visible = showSub;

                this.chkClassicIsolations.Checked = sendcmd("SETTINGSGET|SETUP,UseClassicIsolations") == "1";
            }
            if (_panelType == "INSPIRE")
            {
                string ModuleOffsetMode = sendcmd("SETTINGSGET|SETUP,ModuleOffsetMode");
                if (ModuleOffsetMode == "Loop")
                {
                    this.rbOffsetLoop.Checked = true;
                    this.tbInspireOffset.Text = sendcmd("SETTINGSGET|SETUP,ModuleOffset");
                    if (this.tbInspireOffset.Text.Length == 0)
                    {
                        this.tbInspireOffset.Text = "10";
                    }
                }
                else
                {
                    this.rbOffsetNode.Checked = true;
                    this.tbInspireOffset.Text = sendcmd("SETTINGSGET|SETUP,ModuleOffset");
                    if (this.tbInspireOffset.Text.Length == 0)
                    {
                        this.tbInspireOffset.Text = "100";
                    }
                }

                // Panel 0 Address — the AMX panel number substituted when an
                // event arrives with panel 00 (the wire's "local panel").
                // Service default is 1; mirrors the VB setup form's field.
                this.tbPanelZeroAddress.Text = sendcmd("SETTINGSGET|SETUP,PANELZEROADDRESS");
                if (this.tbPanelZeroAddress.Text.Length == 0)
                {
                    this.tbPanelZeroAddress.Text = "1";
                }
            }
            if (_panelType == "TAKTIS")
            {
                load_taktis_connections();
            }
            if(_panelType == "GALAXY")
            {
                this.tbGalaxyIP.Text = sendcmd("SETTINGSGET|EVENTLISTENIPADDRESS,IPADDRESS");
            }
        }
        // ── Pipe helpers (unchanged) ──────────────────────────────────────────
        private string sendcmd(string cmd, string parameters = "")
        {
            string strcmd = cmd;
            if (!string.IsNullOrEmpty(parameters))
                strcmd += kpipedelim + parameters;
            try { return Task.Run(() => sendserver(strcmd)).Result; }
            catch (Exception ex) { return "Error: " + ex; }
        }

        private Task<string> sendserver(string message) =>
            PipeProtocol.SendAsync(message, 5000);

        // ── Event handlers (original, unchanged) ─────────────────────────────
        private void btApply_Click(object sender, EventArgs e)
        {
            savesettings();
            // sendcmd("ServiceRestart");
        }

        private void btok_Click(object sender, EventArgs e)
        {
            savesettings();
            // sendcmd("ServiceRestart");
            this.Close();
        }

        private void savesettings()
        {
            if (_panelType == "EMAIL")
            {
                sendcmd($"SETTINGSSET|EMAIL,SMTPSERVER,{this.tbname.Text}");
                sendcmd($"SETTINGSSET|EMAIL,LOGINNAME,{this.tbuser.Text}");
                string encryptedPassword = AesDecryptor.EncryptOpenSSLCtr(this.tbpassword.Text, "");
                sendcmd($"SETTINGSSET|EMAIL,PASSWORD,{encryptedPassword}");
                sendcmd($"SETTINGSSET|EMAIL,SMTPPORT,{this.tbport.Text}");
                sendcmd($"SETTINGSSET|EMAIL,FROM,{this.tbfrom.Text}");
                sendcmd($"SETTINGSSET|EMAIL,SMTPAUTHORISATION,{(cbauthorisation.Checked ? "1" : "0")}");
                sendcmd($"SETTINGSSET|EMAIL,DATALOGGING,{(debug.Checked ? "1" : "0")}");
            }
            else
            {
                if (cbComport.SelectedItem is ComboBoxItem item)
                {
                    sendcmd($"SETTINGSSET|PANEL1,COMMPORT,{item.Value}");
                }

                if (_panelType == "SYNCRO")
                {
                    sendcmd($"SETTINGSSET|SETUP,CREATELOG,{(debug.Checked ? "1" : "0")}");
                    sendcmd($"SETTINGSSET|SYNCRO,BAUDRATE,{this.cbBaudRate.Text}");
                    sendcmd($"SETTINGSSET|SYNCRO,DATABITS,{this.cbDataBits.Text}");
                    sendcmd($"SETTINGSSET|SYNCRO,PARITY,{this.cbParity.Text}");
                    sendcmd($"SETTINGSSET|SYNCRO,STOPBITS,{this.cbStopBits.Text}");
                    sendcmd($"SETTINGSSET|PANEL1,AMX1OFFSET,{this.tbOffset.Text}");
                }
                else
                {
                    sendcmd($"SETTINGSSET|SETUP,DATALOGGING,{(debug.Checked ? "1" : "0")}");
                    sendcmd($"SETTINGSSET|SETUP,BAUDRATE,{this.cbBaudRate.Text}");
                    sendcmd($"SETTINGSSET|SETUP,DATABITS,{this.cbDataBits.Text}");
                    sendcmd($"SETTINGSSET|SETUP,PARITY,{this.cbParity.Text}");
                    sendcmd($"SETTINGSSET|SETUP,STOPBITS,{this.cbStopBits.Text}");
                    sendcmd($"SETTINGSSET|SETUP,GIAMX1OFFSET,{this.tbOffset.Text}");
                    if (_panelType == "GENT")
                    {
                        sendcmd($"SETTINGSSET|SETUP,OutStationFaultsGenFault,{(chkOutStationFaults.Checked ? "1" : "0")}");
                        sendcmd($"SETTINGSSET|SETUP,DisplayChkSumFails,{(chkDisplayChkSumFails.Checked ? "1" : "0")}");
                        sendcmd($"SETTINGSSET|SETUP,DisablePanelText,{(chkDisablePanelText.Checked ? "1" : "0")}");
                        sendcmd($"SETTINGSSET|SETUP,DisplayUnknownEvents,{(chkDisplayUnknown.Checked ? "1" : "0")}");
                        sendcmd($"SETTINGSSET|SETUP,EXTENDEDTEXT,{(chkExtendedText.Checked ? "1" : "0")}");
                        sendcmd($"SETTINGSSET|SETUP,EXTENDEDTEXTFILEPATH,{txtFilePath.Text}");
                        sendcmd($"SETTINGSSET|SETUP,UseExtendedTextIfOver,{ExtendedTextifOver.Text}");
                        sendcmd($"SETTINGSSET|SETUP,DELIMITER,{(cboDelimiter.SelectedIndex) + 1}");
                    }
                    if (_panelType == "INSPIRE")
                    {
                        // The Inspire tab's offset is the module offset; the AMX
                        // offset (GIAMX1OFFSET) went out with the generic write
                        // above from the serial-settings tab.
                        sendcmd($"SETTINGSSET|SETUP,ModuleOffset,{this.tbInspireOffset.Text}");
                        sendcmd($"SETTINGSSET|SETUP,ModuleOffsetMode,{(rbOffsetLoop.Checked ? "Loop" : "Node")}");
                        sendcmd($"SETTINGSSET|SETUP,PANELZEROADDRESS,{this.tbPanelZeroAddress.Text}");
                    }
                    if (_panelType == "TAKTIS")
                    {
                        save_taktis_connections();
                    }
                    if (_panelType == "GALAXY")
                    {
                        sendcmd($"SETTINGSSET|SETUP,EVENTLISTENIPADDRESS,{this.tbGalaxyIP.Text}");
                    }

                    if (_panelType == "RSM")
                    {
                        sendcmd($"SETTINGSSET|SETUP,AmxAddress,{this.tbRSMOffset.Text}");
                        sendcmd($"SETTINGSSET|SETUP,ZoneTexts,{(tbRSMAddZone.Checked ? "1" : "0")}");
                        sendcmd($"SETTINGSSET|SETUP,Isolations,{(tbRSMIsolation.Checked ? "1" : "0")}");
                        sendcmd($"SETTINGSSET|SETUP,ZoneTexts,{(tbRSMGlobalReset.Checked ? "1" : "0")}");
                        sendcmd($"SETTINGSSET|SETUP,Timeout,{this.cbNodeTimeout.Text}");
                    }
                }
            }
            sendcmd("SETTINGSSAVE");
        }

        private void btcancel_Click(object sender, EventArgs e) => this.Close();

        private void frmSetup_Load(object sender, EventArgs e)
            => sendcmd("SETTINGSRELOAD");

        private void load_email_groups() => this.tabPage.SelectedTab = tpemail;
        private void load_rsm() => this.tabPage.SelectedTab = tpserialsettings;

        private void chkSubAddressOffset_CheckedChanged(object sender, EventArgs e)
        {
            this.SubAddressOffsetNumber.Visible = chkSubAddressOffset.Checked;
            this.lblSubAddressOffsetNumber.Visible = chkSubAddressOffset.Checked;
        }

        private void bteditemailgroups_Click(object sender, EventArgs e)
            => new frmemaigroups().ShowDialog();

        private void btdiscovery_Click(object sender, EventArgs e)
            => new frmdiscovery().ShowDialog();

        private void btnNodes_Click(object sender, EventArgs e)
            => new frmRSMNodes().ShowDialog();

        private void label7_Click(object sender, EventArgs e) { }
        private void label9_Click(object sender, EventArgs e) { }

        // ── Utility ───────────────────────────────────────────────────────────
        private IEnumerable<Control> GetAllControls(Control root)
        {
            foreach (Control c in root.Controls)
            {
                yield return c;
                foreach (Control child in GetAllControls(c))
                    yield return child;
            }
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            GraphicsPath gp = new GraphicsPath();
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        private void btBrowse_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog openFileDialog = new OpenFileDialog())
            {
                openFileDialog.Title = "Select a File";
                openFileDialog.Filter = "All Files (*.*)|*.*";
                // Common filter examples:
                // "Text Files (*.txt)|*.txt"
                // "Excel Files (*.xlsx)|*.xlsx"
                // "Images (*.jpg;*.png)|*.jpg;*.png"

                if (openFileDialog.ShowDialog() == DialogResult.OK)
                {
                    txtFilePath.Text = openFileDialog.FileName;
                }
            }
        }

        private void rbOffsetLoop_CheckedChanged(object sender, EventArgs e)
        {
            this.tbInspireOffset.Text = sendcmd("SETTINGSGET|SETUP,ModuleOffset");
            if (this.tbInspireOffset.Text.Length == 0)
            {
                this.tbInspireOffset.Text = "10";
            }
        }

        private void rbOffsetNode_CheckedChanged(object sender, EventArgs e)
        {
            this.tbInspireOffset.Text = sendcmd("SETTINGSGET|SETUP,ModuleOffset");
            if (this.tbInspireOffset.Text.Length == 0)
            {
                this.tbInspireOffset.Text = "100";
            }
        }


        // Taktis panel IP config lives in the service's ini as one section
        // per connection ([Connection1], [Connection2], ...) with
        // IPAddress/Mode/PanelNumber/Offset keys — there's no count key, so
        // we read sequentially and stop at the first missing IPAddress
        // (SETTINGSGET already returns "" for keys that aren't set).
        private const int kMaxTaktisConnections = 50;

        // How many Connection* sections existed the last time we asked the
        // service (LoadFormData, or our own previous save) — lets save_taktis_connections
        // work out which trailing sections are now orphaned (e.g. Multi IP
        // shrank from 3 rows to 1, or the user switched back to Single IP)
        // and issue SETTINGSDELETE for exactly those.
        private int _taktisLoadedConnectionCount = 0;

        private void load_taktis_connections()
        {
            var connections = new List<(string IP, string Offset, string Mode)>();
            for (int i = 1; i <= kMaxTaktisConnections; i++)
            {
                string ip = sendcmd($"SETTINGSGET|Connection{i},IPAddress");
                if (string.IsNullOrWhiteSpace(ip)) break;
                string offset = sendcmd($"SETTINGSGET|Connection{i},Offset");
                string mode = sendcmd($"SETTINGSGET|Connection{i},Mode");
                if (string.IsNullOrWhiteSpace(mode)) mode = "Standalone";
                connections.Add((ip, offset, mode));
            }
            _taktisLoadedConnectionCount = connections.Count;

            this.dgvMultiIP.Rows.Clear();
            foreach (var c in connections)
            {
                dgvMultiIP.Rows.Add(c.IP, c.Offset, c.Mode);
            }

            if (connections.Count > 0)
            {
                this.tbSingleIP.Text = connections[0].IP;
                this.tbSingleOffset.Text = connections[0].Offset;
            }

            if (connections.Count > 1)
            {
                this.multi.Checked = true;
                multi_CheckedChanged(this, EventArgs.Empty);
            }
            else
            {
                this.single.Checked = true;
                single_CheckedChanged(this, EventArgs.Empty);
            }

            this.lbLicences.Text = sendcmd("READLICENSEDMAXIPCONNECTIONS");
            
        }

        private void save_taktis_connections()
        {
            int savedCount;
            if (this.single.Checked)
            {
                sendcmd($"SETTINGSSET|Connection1,IPAddress,{this.tbSingleIP.Text}");
                sendcmd($"SETTINGSSET|Connection1,Offset,{this.tbSingleOffset.Text}");
                sendcmd("SETTINGSSET|Connection1,PanelNumber,1");
                sendcmd("SETTINGSSET|Connection1,Mode,Standalone");
                savedCount = 1;
            }
            else
            {
                int panelNumber = 1;
                foreach (DataGridViewRow row in this.dgvMultiIP.Rows)
                {
                    if (row.IsNewRow) continue;
                    string ip = row.Cells[colIPAddress.Index].Value?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(ip)) continue;
                    string offset = row.Cells[colIPOffset.Index].Value?.ToString() ?? "";
                    string mode = row.Cells[colType.Index].Value?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(mode)) mode = "Standalone";

                    sendcmd($"SETTINGSSET|Connection{panelNumber},IPAddress,{ip}");
                    sendcmd($"SETTINGSSET|Connection{panelNumber},Offset,{offset}");
                    sendcmd($"SETTINGSSET|Connection{panelNumber},PanelNumber,{panelNumber}");
                    sendcmd($"SETTINGSSET|Connection{panelNumber},Mode,{mode}");
                    panelNumber++;
                }
                savedCount = panelNumber - 1;
            }

            // Remove sections left over from a previously larger connection
            // list (Multi IP row count went down, or we switched back to
            // Single IP) — requires the service to understand SETTINGSDELETE|Connection{n}.
            for (int i = savedCount + 1; i <= _taktisLoadedConnectionCount; i++)
            {
                sendcmd($"SETTINGSDELETE|Connection{i}");
            }
            _taktisLoadedConnectionCount = savedCount;
        }

        private void single_CheckedChanged(object sender, EventArgs e)
        {
            this.tbSingleIP.Enabled = true;
            this.tbSingleIP.ReadOnly = false;
            this.tbSingleOffset.Enabled = true;
            this.tbSingleOffset.ReadOnly = false;
            this.tbSingleIP.Visible = true;
            this.tbSingleOffset.Visible = true;
            this.label12.Visible = true;
            this.label13.Visible = true;
            this.dgvMultiIP.Visible = false;
            this.lbLicences.Visible = false;
        }

        private void multi_CheckedChanged(object sender, EventArgs e)
        {
            this.tbSingleIP.Enabled = false;
            this.tbSingleIP.ReadOnly = true;
            this.tbSingleOffset.Enabled = false;
            this.tbSingleOffset.ReadOnly = true;
            this.tbSingleIP.Visible = false;
            this.tbSingleOffset.Visible = false;
            this.label12.Visible = false;
            this.label13.Visible = false;
            this.dgvMultiIP.Visible = true;
            this.lbLicences.Visible = true;
        }
    }
}