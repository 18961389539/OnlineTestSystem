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
    public partial class frmElecInput : Form
    {
        float m_fPowerFactor = 0.0f;
        tpZW3414DVals tpzw414;
        public frmElecInput(ref tpZW3414DVals zw414)
        {
            InitializeComponent();
            tpzw414 = zw414;
        }
        public frmElecInput()
        {
            InitializeComponent();           
        }

        private void frmElecInput_FormClosing(object sender, FormClosingEventArgs e)
        {           
            SavePowerFactor();
        }

        private void btnCalculate_Click(object sender, EventArgs e)
        {
            CalculatePower();
        }
        private bool CalculatePower()
        {
            if (!float.TryParse(txtVoltage.Text, out GlobalPara.g_tpZW3414DVals.Volt))  // GlobalPara.g_tpZW3414DVals.Volt
            {
                MessageBox.Show("请输入正确的电压值！");
                return false;
            }
            if (!float.TryParse(txtCurrent.Text, out GlobalPara.g_tpZW3414DVals.Current))
            {
                MessageBox.Show("请输入正确的电流值！");
                return false;
            }

            if (!float.TryParse(txtPowerFactor.Text, out m_fPowerFactor))
            {
                MessageBox.Show("请输入正确的功率因数！");
                return false;
            }
            GlobalPara.g_tpZW3414DVals.Power = GlobalPara.g_tpZW3414DVals.Volt * GlobalPara.g_tpZW3414DVals.Current * m_fPowerFactor;
            txtInPower.Text = GlobalPara.g_tpZW3414DVals.Power.ToString();
            return true;
        }

        /// <summary>
        /// 保存功率因数
        /// </summary>
        /// <returns></returns>
        private bool SavePowerFactor()
        {
            IniIO iniOp = new IniIO(System.AppDomain.CurrentDomain.SetupInformation.ApplicationBase + "ConditionSet.ini");
            iniOp.IniWriteValue("POWER", "POWERFACTOR", txtPowerFactor.Text.Trim());
            return true;
        }
        /// <summary>
        /// 读取功率因数
        /// </summary>
        /// <returns></returns>
        private bool ReadPowerFactor()
        {
            IniIO iniOp = new IniIO(System.AppDomain.CurrentDomain.SetupInformation.ApplicationBase + "ConditionSet.ini");
            string strPowerFactor= iniOp.IniReadValue("POWER", "POWERFACTOR");
            this.txtPowerFactor.Text = strPowerFactor;
            if(!float.TryParse(strPowerFactor, out m_fPowerFactor))
            {
                MessageBox.Show("功率因数设置错误，请重新设置");
                return false;
            }
            return true;
        }

        private void frmElecInput_Load(object sender, EventArgs e)
        {
            ReadPowerFactor();
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            DialogResult dr = MessageBox.Show(this, "Cancel将导致测试中断，Cancel单击“是”，\r\n Not Cancel单击“否”", "关闭提示", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (dr == DialogResult.Yes)
            {
                this.DialogResult = DialogResult.Cancel;
                this.Close();
            }
            else
            {
                return;
            }            
        }

        private void btnConfirm_Click(object sender, EventArgs e)
        {
            if(txtInPower.Text.Trim()==string.Empty)
            {
                CalculatePower();
            }
            this.DialogResult = DialogResult.OK;
        }
        protected override void WndProc(ref Message msg) 
        {  
            const int WM_SYSCOMMAND = 0x0112; 
            const int SC_CLOSE = 0xF060;  
            if (msg.Msg == WM_SYSCOMMAND && ((int)msg.WParam == SC_CLOSE))  
            {   // 点击winform右上关闭按钮    // 加入想要的逻辑处理   
                DialogResult dr = MessageBox.Show(this, "关闭将导致测试中断，关闭单击“是”，\r\n不关闭单击“否”","关闭提示",MessageBoxButtons.YesNo,MessageBoxIcon.Question);
                if(dr==DialogResult.Yes)
                {
                    this.DialogResult = DialogResult.Cancel;
                    this.Close();
                }
                else
                {
                    return;
                }
                return; 
            }  
            base.WndProc(ref msg);
        } 

    }
}
