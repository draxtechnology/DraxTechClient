using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using static System.Net.Mime.MediaTypeNames;

namespace DraxClient
{
    public partial class frmAbout : Form
    {
        private const char kpipedelim = '|';

        public frmAbout()
        {
            this.TopMost = true;
            InitializeComponent();

            string clientVersion = Assembly.GetEntryAssembly().GetCustomAttribute<AssemblyFileVersionAttribute>().Version;
            lblclientversion.Text = "Client Version: V" + clientVersion;

            string _panelType = sendcmd("GetPanelType");
            string versions = sendcmd("GETVERSIONS");
            string[] parts = versions.Split('|');
            lblversion.Text = "Service Version: V" + (parts.Length > 0 && !parts[0].StartsWith("Error") ? parts[0] : "Unavailable");
            lblpanelversion.Text = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(_panelType.ToLower()) + " Panel Version: V" + (parts.Length > 1 ? parts[1] : "Unavailable");
            lbNwm.Text = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(_panelType.ToLower());
        }

        private string sendcmd(string cmd, string parameters = "")
        {
            string strcmd = cmd;
            if (!string.IsNullOrEmpty(parameters))
                strcmd += kpipedelim + parameters;
            try { return Task.Run(() => sendserver(strcmd)).Result; }
            catch { return "Error"; }
        }

        private Task<string> sendserver(string message) =>
            PipeProtocol.SendAsync(message, 3000);

        private void btok_Click(object sender, EventArgs e)
        {
            this.Close();
        }

        private void btcopy_Click(object sender, EventArgs e)
        {
            string info = lblversion.Text + Environment.NewLine
                        + lblpanelversion.Text + Environment.NewLine
                        + lblclientversion.Text;
            Clipboard.SetText(info);
        }

        private void frmAbout_Load(object sender, EventArgs e)
        {
            this.lbcopyright.Text = "Copyright Drax Ltd 2007 - " + System.DateTime.Now.Year.ToString();
        }

        private void timer1_Tick(object sender, EventArgs e)
        {
            this.Close();
        }
    }
}
