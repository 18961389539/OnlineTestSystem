using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;


namespace AirPerformanceTestSystem
{
    public partial class frmSplash : Form
    {
        

        public frmSplash()
        {
            

            InitializeComponent();
        }


        private void frmSplash_Load(object sender, EventArgs e)
        {
            int formWidth = this.Width/2;
            btnIEC.Left = formWidth - btnIEC.Width / 2;
            btnASTM.Left = formWidth - btnASTM.Width / 2;

            string strPath = System.AppDomain.CurrentDomain.SetupInformation.ApplicationBase + "ConditionSet.ini";
            IniIO iniOp = new IniIO(strPath);
            string val = iniOp.IniReadValue("IECASTM", "VALUE");
            int iIECASTM=int.Parse( val);
            
            switch (iIECASTM)
            {
                case 1:
                    this.btnIEC.Enabled = true;
                    this.btnASTM.Enabled = false;
                    break;
                case 2:
                    this.btnIEC.Enabled = false;
                    this.btnASTM.Enabled = true;
                    break;
                case 3:
                    this.btnIEC.Enabled = true;
                    this.btnASTM.Enabled = true;
                    break;
            }
        }

        private void btnIEC_Click(object sender, EventArgs e)
        {
            GlobalPara.g_tpRecHead.BoxID = "B";
            this.DialogResult = DialogResult.OK;
            this.Close();
        }

        private void btnASTM_Click(object sender, EventArgs e)
        {
            GlobalPara.g_tpRecHead.BoxID = "A";
            this.DialogResult = DialogResult.OK;
            this.Close();
        }

     
      
    }
}
