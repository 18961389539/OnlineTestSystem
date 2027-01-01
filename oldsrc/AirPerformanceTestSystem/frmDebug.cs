using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

using System.IO.Ports;
using System.IO;
using AirPerformanceTestSystem.Device;
using System.Threading;
using csMCC1410;
using MCC1410B;

namespace AirPerformanceTestSystem
{
    public partial class frmDebug : Form
    {
       // private SerialPort serialPortConst211=new SerialPort();

        //private SerialPort spADAM4012 = new SerialPort();
        //private SerialPort spDWSPT5W = new SerialPort();
        //private SerialPort spR4I4D = new SerialPort();
        //private SerialPort spZW3414D = new SerialPort();
        //private SerialPort spSDD4040 = new SerialPort();

        bool flag = false;

        private BackgroundWorker bgwVacuum = new BackgroundWorker();

       
        public frmDebug()
        {          
            InitializeComponent();
            
        }
        /// <summary>
        /// 初始化孔径
        /// </summary>
        private void InitHoles()
        {
            cmbHoles.Items.Clear();
            for(int i=1;i<GlobalPara.g_tpHole.Length;i++)
            {
                cmbHoles.Items.Add(GlobalPara.g_tpHole[i].HoleSize);
            }
            cmbHoles.SelectedIndex = 0;

            txtIECHole.Text = GlobalPara.HolesCFG.HolesB;
            txtIECK.Text = GlobalPara.HolesCFG.HKB;
            txtASTMHole.Text = GlobalPara.HolesCFG.HolesA;
            txtASTMK.Text = GlobalPara.HolesCFG.HKA;
        }

       

        private void frmDebug_Load(object sender, EventArgs e)
        {           
            InitHoles();
            bgwVacuum.WorkerSupportsCancellation = true;
            bgwVacuum.DoWork += new DoWorkEventHandler(bgwVacuum_Work);
            bgwVacuum.RunWorkerCompleted += new RunWorkerCompletedEventHandler(bgwVacuum_WorkerCompleted);
            if(GlobalPara.g_PowerSet.UseDCPower==0)
            {
                groupDCPower.Visible = false;
            }
            if (GlobalPara.g_PowerSet.UseACPower == 0)
            {
                groupACPower.Visible = false;
            }
            txtDCVol.Text = GlobalPara.g_tpProgram.VoltSpec.ToString("0.0");
            txtDCVolBC.Text = GlobalPara.g_PowerSet.DCVCompensation.ToString("0.0");
            if(GlobalPara.RPMDev==null)
            {
                groupRPM.Visible = false;
            }
        }

        private void btExit_Click(object sender, EventArgs e)
        {
            this.Close();
        }

        /// <summary>
        /// 读取真空度值
        /// 此处可实现欧美标双工位用不同真空度表，还未实现
        /// </summary>
        /// <returns></returns>
        private bool ReadVacuum()
        {
            Console.WriteLine("ReadVacuum");
            float m_VacuumVal = 0.0f;
            try
            {
                if (!GlobalPara.PresureDev.ReadValue(GlobalPara.spCONST218, ref m_VacuumVal)) return false;
                txtVacuum.Text = m_VacuumVal.ToString();
            }
            catch (Exception ex)
            {
                MessageBox.Show("读取真空度出错:" + ex.ToString());
                return false;
            }
            return true;
        }

        private void btTemRH_Click(object sender, EventArgs e)
        {
            ReadCTM();
        }

        /// <summary>
        /// 读取温湿度值
        /// </summary>
        /// <param name="nCruHole">当前孔径尺寸</param>
        /// <returns></returns>
        private bool ReadCTM()
        {
            Console.WriteLine("ReadCTM");
            tpDWSPT5WVal dwsp = new tpDWSPT5WVal();
            int nRetry = 0;
        Re_Read:
            if (!GlobalPara.TempHumiDev.ReadValue(GlobalPara.spBDSWL, ref dwsp))
            {
                if (nRetry < 2)
                {
                    nRetry += 1;
                    goto Re_Read;
                }              
            }
            else
            {
                this.txtTemp.Text = dwsp.Temperature.ToString("00.0");
                this.txtRH.Text = dwsp.Humidity.ToString("00");
                this.txtPress.Text = dwsp.Atmo_Pressure.ToString("000.0");
                if (dwsp.Atmo_Pressure <= 95 || dwsp.Atmo_Pressure >= 107)
                {
                    this.txtPress.Text = "101.3";
                }
                if (dwsp.Humidity > 80 || dwsp.Humidity < 10)
                {
                    this.txtRH.Text = "60";
                }
                if (dwsp.Temperature > 35 || dwsp.Temperature < 5)
                {
                    this.txtTemp.Text = "20";
                }
            }


            return true;
        }

        private void btVacuum_Click(object sender, EventArgs e)
        {
            txtVacuum.Text = "";
            if (chkVacuum.Checked ==true)
            {
                //ReadVacuum();
                if (!bgwVacuum.CancellationPending)
                {
                    bgwVacuum.RunWorkerAsync();
                }
            }
            else
            {
                ReadVacuum();
            }
        }

        private void bgwVacuum_WorkerCompleted(object sender, RunWorkerCompletedEventArgs e)
        {
            if (e.Error != null)
            {
                MessageBox.Show("读取真空度后台进程出错");
            }
        }

        /// <summary>
        /// backgrounder 读取真空度值
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void bgwVacuum_Work(object sender, DoWorkEventArgs e)
        {
            while (true)
            {
                ReadVacuum();
                Console.WriteLine("ReadVacuum");
                if (bgwVacuum.CancellationPending)
                {
                    e.Cancel = true;
                    // MessageBox.Show("读取转速进程取消");
                    break;
                }

            }
        }

        private void btnElecPar_Click(object sender, EventArgs e)
        {
            if (!GlobalPara.ElectricDev.ReadElecPara(GlobalPara.spQZ871, ref GlobalPara.g_tpZW3414DVals))
            {
                return;
            }
            txtVol.Text = GlobalPara.g_tpZW3414DVals.Volt.ToString("000.0");
            txtCur.Text = GlobalPara.g_tpZW3414DVals.Current.ToString("00.0");
            txtPow.Text = GlobalPara.g_tpZW3414DVals.Power.ToString("0000.0");
            txtPF.Text = GlobalPara.g_tpZW3414DVals.Freqency.ToString("00");
        }

       
        private void btnBoxA_Click(object sender, EventArgs e)
        {
            //if (HHC_R414D.WriteSingleY(spR4I4D,2, 1, 1))
            //{
            //    btnBoxA.BackColor = Color.Green;
            //    btnBoxB.BackColor = Control.DefaultBackColor;
            //}           
        }

        private void btnBoxB_Click(object sender, EventArgs e)
        {
            //if (HHC_R414D.WriteSingleY(spR4I4D, 2, 1, 0))
            //{
            //    btnBoxB.BackColor = Color.Green;
            //    btnBoxA.BackColor = Control.DefaultBackColor;
            //}            
        }

        private void btnReadRpm_Click(object sender, EventArgs e)
        {          
            if(GlobalPara.RPMDev==null)
            {
                return;
            }
            A2_SDD4040_AD1.RPMStartTime = Environment.TickCount;
            Thread.Sleep(2000);
            UInt16 tmpUint = 0;
            if(!GlobalPara.RPMDev.ReadOnePulse(GlobalPara.spSDD4040, 1, 1, ref tmpUint))
            {
                MessageBox.Show("读取转速失败,请重试");
                return;
            }
            A2_SDD4040_AD1.RPMEndTime = Environment.TickCount;
            int second = (A2_SDD4040_AD1.RPMEndTime - A2_SDD4040_AD1.RPMStartTime) / 1000;
            int iRPM =60* tmpUint / second;
            txtRPM.Text = iRPM.ToString();

        }

        private void frmDebug_FormClosed(object sender, FormClosedEventArgs e)
        {
           
        }

        
        private void chkVacuum_CheckedChanged(object sender, EventArgs e)
        {
            if (chkVacuum .Checked ==true )
            {
                if (!bgwVacuum.CancellationPending)
                {
                    bgwVacuum.RunWorkerAsync();
                }
            }
            else
            {
                bgwVacuum.CancelAsync();
            }
        }

        #region 轴卡操作
        private bool HomeMoveBegin()
        {
            try
            {

                if (MCC1410.YK_check_done(GlobalPara.g_MCC1410Para.AxisNum) == 0) //如果正在运行，先停止
                {
                    MCC1410.YK_immediate_stop(GlobalPara.g_MCC1410Para.AxisNum);
                    Thread.Sleep(Convert.ToInt32(GlobalPara.g_MCC1410Para.AccTime * 1000));
                }
                //先打开泄压气缸
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.XieYaIONum, 1);
                Thread.Sleep(1000);
                //打开压紧气缸
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.YaJinIONum, 1);
                Thread.Sleep(1000); //等等气缸到位
                if (GlobalPara.g_tpRecHead.BoxID == "B")
                {
                    if (MCC1410.YK_in_bit(GlobalPara.g_MCC1410Para.HouTuiDaoWeiB) == 1)
                    {
                        MessageBox.Show("转盘没有后退到位，取消回零动作，请检查供气是否正常");
                        return false;
                    }
                }
                else
                {
                    if (MCC1410.YK_in_bit(GlobalPara.g_MCC1410Para.HouTuiDaoWeiA) == 1)
                    {
                        MessageBox.Show("转盘没有后退到位，取消回零动作，请检查供气是否正常");
                        return false;
                    }
                }
                //if (MCC1410.YK_in_bit(GlobalPara.g_MCC1410Para.HouTuiDaoWeiB) == 1)
                //{
                //    MessageBox.Show("转盘没有后退到位，取消回零动作，请检查供气是否正常");
                //    return false;
                //}

                MCC1410.YK_home_move(GlobalPara.g_MCC1410Para.AxisNum, GlobalPara.g_MCC1410Para.BeginSpeed, (1) * GlobalPara.g_MCC1410Para.Dir * GlobalPara.g_MCC1410Para.DrvSpeed, GlobalPara.g_MCC1410Para.AccTime);
                int timeout = 0;
                while (MCC1410.YK_check_done(GlobalPara.g_MCC1410Para.AxisNum) == 0) //4为遇到原点停止,0为正在运行
                {
                    Thread.Sleep(1000);
                    timeout += 1;
                    if (timeout >= 60) //1分钟
                    {
                        MessageBox.Show("回零超时");
                        return false;
                    }
                }
                //位置清零
                MCC1410.YK_set_command_pos(GlobalPara.g_MCC1410Para.AxisNum, 0);
                return true;
            }
            catch { }
            return false;
        }
        /// <summary>
        /// 切换孔径，并压紧或松开，true压紧，false松开
        /// </summary>
        /// <param name="bOn"></param>
        /// <returns></returns>
        private bool YK_LoadHole(bool bOn,int pos)
        {
            try
            {
                if (MCC1410.YK_check_done(GlobalPara.g_MCC1410Para.AxisNum) == 0)
                {
                    MessageBox.Show("电机运行中，请稍后...");
                    return false;
                }
                //先打开泄压气缸
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.XieYaIONum, 1);
                Thread.Sleep(1000);
                //打开压紧气缸
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.YaJinIONum, 1);
                Thread.Sleep(1000); //等等气缸到位
                if (GlobalPara.g_tpRecHead.BoxID == "B")
                {
                    if (MCC1410.YK_in_bit(GlobalPara.g_MCC1410Para.HouTuiDaoWeiB) == 1)
                    {
                        MessageBox.Show("转盘没有后退到位，取消回零动作，请检查供气是否正常");
                        return false;
                    }
                }
                else
                {
                    if (MCC1410.YK_in_bit(GlobalPara.g_MCC1410Para.HouTuiDaoWeiA) == 1)
                    {
                        MessageBox.Show("转盘没有后退到位，取消回零动作，请检查供气是否正常");
                        return false;
                    }
                }
                //if (MCC1410.YK_in_bit(GlobalPara.g_MCC1410Para.HouTuiDaoWeiB) == 1)
                //{
                //    MessageBox.Show("转盘没有后退到位，取消换孔动作，请检查供气是否正常");
                //    return false;
                //}

                //旋转到指定孔径，走绝对位置，梯形加速度
                MCC1410.YK_start_ta_move(GlobalPara.g_MCC1410Para.AxisNum,
                    pos,
                    GlobalPara.g_MCC1410Para.BeginSpeed,
                    GlobalPara.g_MCC1410Para.DrvSpeed,
                    GlobalPara.g_MCC1410Para.AccTime);

                int timeout = 0;
                while (MCC1410.YK_check_done(GlobalPara.g_MCC1410Para.AxisNum) == 0) //0为正在运行
                {
                    Thread.Sleep(500);
                    timeout += 1;
                    if (timeout >= 120) //1分钟
                    {
                        MessageBox.Show("运动到"+pos.ToString()+"超时");                        
                        return false;
                    }
                }
                if(bOn)
                {
                    //关闭泄压气缸
                    MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.XieYaIONum, 0);
                    //关闭压紧气缸
                    MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.YaJinIONum, 0);
                    Thread.Sleep(1000); //等待压紧
                }
                return true;
            }
            catch { }

            return false;
        }

        #endregion

        private void btnHome_Click(object sender, EventArgs e)
        {
            HomeMoveBegin();
        }

        private void btnStop_Click(object sender, EventArgs e)
        {
            MCC1410.YK_immediate_stop(0);
        }

        private void btnXieyaOpen_Click(object sender, EventArgs e)
        {
            //打开泄压气缸
            MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.XieYaIONum, 1);
            
        }

        private void btnXieyaClose_Click(object sender, EventArgs e)
        {
            //打开泄压气缸
            MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.XieYaIONum, 0);
        }

        private void btnYajinOpen_Click(object sender, EventArgs e)
        {
            //打开压紧气缸
            MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.YaJinIONum, 1);
        }

        private void btnYajinClose_Click(object sender, EventArgs e)
        {
            //关闭压紧气缸
            MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.YaJinIONum, 0);
        }
        private void btnOpenPower_Click(object sender, EventArgs e)
        {
            //关闭DC供电
            MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.DCIONum, 1);
            //打开AC电源
            MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.ACIONum, 0);
        }

        private void btnClosePower_Click(object sender, EventArgs e)
        {
            //关闭AC电源
            MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.ACIONum, 1);
            //打开DC供电
            MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.DCIONum, 0);
        }
        private void btnSwitchHole_Click(object sender, EventArgs e)
        {
            int index = cmbHoles.SelectedIndex;
            if (GlobalPara.g_tpRecHead.BoxID == "B")
            {
                YK_LoadHole(false, GlobalPara.g_MCC1410Para.HolePosB[index + 1]);
            }
            else
            {
                YK_LoadHole(false, GlobalPara.g_MCC1410Para.HolePosA[index + 1]);
            }
            //if (!YK_LoadHole(false, GlobalPara.g_MCC1410Para.HolePosB[index+1]))
            //{

            //}
        }

        private void btnMCC_Click(object sender, EventArgs e)
        {
            Form1 frm = new Form1();
            frm.Show();
        }

        private void btnChangeUnit_Click(object sender, EventArgs e)
        {
            try
            {
                string unit = txtUnit.Text.Trim();
                if(unit!="")
                {
                    GlobalPara.PresureDev.SwitchUnit(GlobalPara.spCONST218,unit);
                }
            }
            catch { }
        }

        private void btnSaveK_Click(object sender, EventArgs e)
        {
            try
            {
                lblAmend.Text = "---";
                string txtAHole = txtASTMHole.Text;
                string txtAHK = txtASTMK.Text.Trim();
                string txtIHole = txtIECHole.Text.Trim();
                string txtIHK = txtIECK.Text.Trim();
                string[] ahos = txtAHole.Split(',');
                string[] ak = txtAHK.Split(',');
                string[] ihos = txtIHole.Split(',');
                string[] ik = txtIHK.Split(',');
                if (ahos.Length != ak.Length || ihos.Length!= ik.Length)
                {
                    MessageBox.Show("孔径数量和系数数量不匹配，请检查修改后再保存");
                    lblAmend.Text = "孔径数量和系数数量不匹配" + DateTime.Now.ToString("yyyyMMdd HH:mm:ss");
                    return;
                }                
                GlobalPara.HolesCFG.HKA = txtAHK;
                GlobalPara.HolesCFG.HKB = txtIHK;
                if(GlobalPara.SaveHolesCfg())
                {
                    AirParaCompute.InitHoles(GlobalPara.g_tpRecHead.BoxID);
                    lblAmend.Text = "已修改"+DateTime.Now.ToString("yyyyMMdd HH:mm:ss");
                }
                else
                {
                    lblAmend.Text = "修改失败" + DateTime.Now.ToString("yyyyMMdd HH:mm:ss");
                }
                
            }
            catch(Exception ex)
            {
                MessageBox.Show(ex.Message);
                lblAmend.Text = "出错";
            }
        }

        private void btnSetDCV_Click(object sender, EventArgs e)
        {
            string dcv=txtDCVol.Text.ToString();
            string dcvbc=txtDCVolBC.Text.ToString();
            if(!dcv.IsNumeric() || !dcvbc.IsNumeric())
            {
                MessageBox.Show("请输入正确的数字");
                return;
            }
            float fdcv=float.Parse(dcv);
            float fdcvbc=float.Parse(dcvbc);
            bool bret= GlobalPara.DCPower.SetTargetVol(GlobalPara.spDCPower,GlobalPara.g_PowerSet.DCVDecimalPlaces, fdcv+ fdcvbc);
            if (bret)
            {
                MessageBox.Show("设置电源电压成功");
            }
            else
            {
                MessageBox.Show("设置电源电压失败");
            }
        }

        private void btnDCRead_Click(object sender, EventArgs e)
        {
            txtDCOutVol.Text = "";
            float val = 0;
            bool bret = GlobalPara.DCPower.ReadCurOutVol(GlobalPara.spDCPower, GlobalPara.g_PowerSet.DCVDecimalPlaces, ref val);
            if (bret)
            {
                txtDCOutVol.Text = val.ToString("0.00");
                MessageBox.Show("读取输出电压成功");
            }
            else
            {
                MessageBox.Show("读取输出电压失败");
            }
        }

        private void btnDCOut_Click(object sender, EventArgs e)
        {
            if (!GlobalPara.DCPower.PowerOutPut(GlobalPara.spDCPower, true))
            {
                MessageBox.Show("直流电源输出失败");               
            }
            else
            {
                MessageBox.Show("直流电源输出成功");
            }
        }

        private void btnDCShut_Click(object sender, EventArgs e)
        {
            if (!GlobalPara.DCPower.PowerOutPut(GlobalPara.spDCPower, false))
            {
                MessageBox.Show("直流电源关闭输出失败");
            }
            else
            {
                MessageBox.Show("直流电源关闭输出成功");
            }
        }

        private void btnZERO_Click(object sender, EventArgs e)
        {
            if (!GlobalPara.PresureDev.Zero(GlobalPara.spCONST218))
            {
                txtVacuum.Text = "已清零";
            }
            else
            {
                txtVacuum.Text = "清零失败";
            }
            
        }
    }
}
