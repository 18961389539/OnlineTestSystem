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
using AirPerformanceTestSystem.Device;
using System.Threading;
using System.Xml.Linq;
using MyDB;
using csMCC1410;
using NPOI.Util;
using NPOI.SS.Formula.Functions;


namespace AirPerformanceTestSystem
{
    public partial class frmTest : Form
    {
        //static public AxXtremeSkinFramework.AxSkinFramework skinFramework;
        //static string skinFolder = System.AppDomain.CurrentDomain.SetupInformation.ApplicationBase;

        private List<CheckBox> _listcbox =new List<CheckBox>();
        MyDB.Database ref_db = GlobalPara.g_db;

        private System.Windows.Forms.Timer TimerTest = new System.Windows.Forms.Timer();
        private System.Timers.Timer TimerRPM = new System.Timers.Timer();
        /// <summary>
        /// 后台读取转速
        /// </summary>
        private BackgroundWorker bgwRPM = new BackgroundWorker();

        private const int STEP_PRESET = 1;
        private const int STEP_WARMUP = 2;
        private const int STEP_LOAD = 3;
        private const int STEP_LOADFORSTABLE = 4;
        private const int STEP_READ = 5;
        private const int STEP_UNLOAD = 6;
        private const int STEP_SWITCHHOLE = 7;
        private const int STEP_SWITCHSTABLE = 8;                                                                         //'吸尘器实现热平衡的过程；
        private const int STEP_FAIL = 9;
        private const int STEP_PASS = 10;

        private const int STOPMODE_NORMAL = 0;  //正常结束测试
        private const int STOPMODE_MANUAL = 1;  //手动结束测试
        private const int STOPMODE_FAIL = 2;  //测试FAIL结束

        private const int COLOR_H = 0xCC;
        private const int COLOR_P1 = 0x10CC00;
        private const int COLOR_P2 = 0xCC0000;
        private const int COLOR_ETA = 0x10CCCC;

        /// <summary>
        /// true手动测试，false自动测试
        /// </summary>
        private bool m_TestModeManual = false;

        /// <summary>
        /// 是否是直流，不是则是交流
        /// </summary>
        private bool m_IsDC=false;
        /// <summary>
        /// 防止timer控件重入
        /// </summary>
        private int iTestTimerLock = 0;
        /// <summary>
        /// 防止TimerElec重入
        /// </summary>
        private int iTimerElecLock = 0;
        /// <summary>
        /// 防止TimerRPM重入
        /// </summary>
        private int iTimerRPMLock = 0;

        private bool  m_bTimerDeny=false;

        /// <summary>
        /// 转速值
        /// </summary>
        private UInt16 m_intRPM;

        //private SerialPort spADAM4012=new SerialPort();
        //private SerialPort spDWSPT5W = new SerialPort();
        //private SerialPort spR4I4D = new SerialPort();
        //private SerialPort spZW3414D = new SerialPort();
        //private SerialPort spSDD4040 = new SerialPort();
        /// <summary>
        /// 真空度值
        /// </summary>
        private Single m_VacuumVal;
        /// <summary>
        /// 强制退出变量
        /// </summary>
        private bool m_bForceExit;
        //private double  AmendA;                                                                          //A修正值
        //private double  AmendB;



        //protected override void OnVisibleChanged(EventArgs e)    //=========================窗体皮肤
        //{
        //    base.OnVisibleChanged(e);

        //    if (this.Visible)
        //    {
        //        skinFramework.ApplyWindow(this.Handle.ToInt32());
        //        //skinFramework.EnableThemeDialogTexture(this.groupBox1.Handle.ToInt32(), 6);
        //        //skinFramework.EnableThemeDialogTexture(this.groupBox2.Handle.ToInt32(), 6);
        //        this.BackColor = skinFramework.GetColor(XtremeSkinFramework.XTPColorManagerColor.STDCOLOR_BTNFACE);
        //        InittxtColor();
        //    }
        //}      

        public frmTest()
        {
            ////=========================窗体皮肤
            //skinFramework = new AxXtremeSkinFramework.AxSkinFramework();
            //((System.ComponentModel.ISupportInitialize)(skinFramework)).BeginInit();
            //this.Controls.Add(skinFramework);
            //((System.ComponentModel.ISupportInitialize)(skinFramework)).EndInit();
            //skinFramework.LoadSkin(skinFolder + "Office2010.cjstyles", "");
            //this.BackColor = skinFramework.GetColor(XtremeSkinFramework.XTPColorManagerColor.STDCOLOR_BTNFACE);
            ////=========================窗体皮肤

            InitializeComponent();
           

            //TimerRPM.Enabled = false;
            //TimerRPM.Interval = 1000;
            //TimerRPM.Elapsed += new System.Timers.ElapsedEventHandler(TimerRPM_Elapsed);

            bgwRPM.WorkerSupportsCancellation = true;
            bgwRPM.DoWork += new DoWorkEventHandler(bgwReadRPM_Work);
            bgwRPM.RunWorkerCompleted += new RunWorkerCompletedEventHandler(bgwRPM_WorkerCompleted);
            
        }

        private void frmTest_Load(object sender, EventArgs e)
        {
            TimerTest.Enabled = false;
            TimerTest.Interval = 1000;
            TimerTest.Tick += new EventHandler(TimerTest_Tick);
            timerElec.Enabled = false;
            timerElec.Interval = 500;
            timerElec.Tick += new EventHandler(timerElec_Tick);

            if (!InitMCC1410())
            {
                Environment.Exit(0);
                return;
            }
            ref_db.InitDB(); //载入数据库
            GlobalPara.InitCOM();

            addCheckboxToList();  // 将所有孔径加入一个List
            AirParaCompute.InitHoles(GlobalPara.g_tpRecHead.BoxID);
            InitCheckboxText();
            GetRecInfo();           
            InitStartValues();
            cbAll.Checked = true;
            InittxtColor();
           
            
            if(GlobalPara.g_tpProgram.IsUseRpm)
            {
                bgwRPM.RunWorkerAsync();
            }
            
            timerElec.Start();
        }
        #region  轴卡相关
        private bool InitMCC1410()
        {
            try
            {
                int nCard = MCC1410.YK_board_init();//板卡初始化
                if (nCard <= 0)
                {
                    MessageBox.Show("没有找到控制卡,程序退出", "警告");
                    return false;
                }
                if(!GetYKBoardPara())
                {
                    MessageBox.Show("轴卡参数读取失败，请检查设置文件是否有无或者缺失");
                    return false;
                }
                //
                MCC1410.YK_set_pls_outmode(GlobalPara.g_MCC1410Para.AxisNum, 1); //脉冲加方向，上升沿有效
                MCC1410.YK_set_sd(GlobalPara.g_MCC1410Para.AxisNum, 0); //减速点无效
                return true;
            }
            catch { }
            return false;
        }
        /// <summary>
        /// 初始化轴卡参数
        /// </summary>
        /// <returns></returns>
        private bool GetYKBoardPara()
        {
            try
            {
                IniIO iniOp = new IniIO(GlobalPara.strYKParaPath);
                GlobalPara.g_MCC1410Para = new MCC1410Para();
                GlobalPara.g_MCC1410Para.AxisNum = Convert.ToInt16(iniOp.IniReadValue("BasePARA", "AxisNum"));
                GlobalPara.g_MCC1410Para.YaJinIONum = Convert.ToInt16(iniOp.IniReadValue("BasePARA", "YaJinIONum"));
                GlobalPara.g_MCC1410Para.XieYaIONum = Convert.ToInt16(iniOp.IniReadValue("BasePARA", "XieYaIONum"));
                GlobalPara.g_MCC1410Para.ACIONum = Convert.ToInt16(iniOp.IniReadValue("BasePARA", "ACIONum"));                
                GlobalPara.g_MCC1410Para.DCIONum = Convert.ToInt16(iniOp.IniReadValue("BasePARA", "DCIONum"));
                //HouTuiDaoWei
                GlobalPara.g_MCC1410Para.HouTuiDaoWeiB = Convert.ToInt16(iniOp.IniReadValue("BasePARA", "HouTuiDaoWeiB"));
                GlobalPara.g_MCC1410Para.HouTuiDaoWeiA = Convert.ToInt16(iniOp.IniReadValue("BasePARA", "HouTuiDaoWeiA"));
                GlobalPara.g_MCC1410Para.BeginSpeed = Convert.ToInt32(iniOp.IniReadValue("BasePARA", "BeginSpeed"));
                GlobalPara.g_MCC1410Para.DrvSpeed = Convert.ToInt32(iniOp.IniReadValue("BasePARA", "DrvSpeed"));
                GlobalPara.g_MCC1410Para.AccTime = Convert.ToDouble(iniOp.IniReadValue("BasePARA", "AccTime"));
                GlobalPara.g_MCC1410Para.Dir = Convert.ToInt32(iniOp.IniReadValue("BasePARA", "Dir"));
                string[] strholesB= iniOp.IniReadValue("PosPara", "HolePosB").Split(',');
                GlobalPara.g_MCC1410Para.HolePosB.Clear();
                for (int i=0;i<strholesB.Length;i++)
                {
                    GlobalPara.g_MCC1410Para.HolePosB.Add(Convert.ToInt32(strholesB[i]));
                }
                string[] strholesA = iniOp.IniReadValue("PosPara", "HolePosA").Split(',');
                GlobalPara.g_MCC1410Para.HolePosA.Clear();
                for (int i = 0; i < strholesA.Length; i++)
                {
                    GlobalPara.g_MCC1410Para.HolePosA.Add(Convert.ToInt32(strholesA[i]));
                }

                return true;
            }
            catch { }
            return false;
        }
        /// <summary>
        /// 原点复位，复位完成即停在最大孔位置
        /// </summary>
        /// <returns></returns>
        private bool HomeMoveBegin()
        {           
            try
            {
                SetStatusMsg("回零中...", GlobalPara.COLOR_WORK);
                if (MCC1410.YK_check_done(GlobalPara.g_MCC1410Para.AxisNum) == 0) //如果正在运行，先停止
                {
                    MCC1410.YK_immediate_stop(GlobalPara.g_MCC1410Para.AxisNum);
                    Thread.Sleep(Convert.ToInt32( GlobalPara.g_MCC1410Para.AccTime*1000));
                }
                
                //先打开泄压气缸
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.XieYaIONum, 1);
                Thread.Sleep(1000);
                //打开压紧气缸
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.YaJinIONum, 1);
                Thread.Sleep(1000);//等待打开
                if(GlobalPara.g_tpRecHead.BoxID=="B")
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
                

                MCC1410.YK_home_move(GlobalPara.g_MCC1410Para.AxisNum, GlobalPara.g_MCC1410Para.BeginSpeed, (1) * GlobalPara.g_MCC1410Para.Dir * GlobalPara.g_MCC1410Para.DrvSpeed, GlobalPara.g_MCC1410Para.AccTime);
                int timeout =0;
                while (MCC1410.YK_check_done(GlobalPara.g_MCC1410Para.AxisNum) ==0) //4为遇到原点停止,0为正在运行
                {
                    Thread.Sleep(500);
                    timeout += 1;
                    if(timeout>=240) //2分钟
                    {
                        SetStatusMsg("回零超时", GlobalPara.COLOR_FAIL);
                        return false;                        
                    }
                }
                //位置清零
                MCC1410.YK_set_command_pos(GlobalPara.g_MCC1410Para.AxisNum, 0);
                if(GlobalPara.g_tpRecHead.BoxID=="B")
                {
                    //旋转到第一个孔
                    MCC1410.YK_start_ta_move(GlobalPara.g_MCC1410Para.AxisNum,
                    GlobalPara.g_MCC1410Para.HolePosB[1],
                    GlobalPara.g_MCC1410Para.BeginSpeed,
                    GlobalPara.g_MCC1410Para.DrvSpeed,
                    GlobalPara.g_MCC1410Para.AccTime);
                }
                else
                {
                    //旋转到第一个孔
                    MCC1410.YK_start_ta_move(GlobalPara.g_MCC1410Para.AxisNum,
                    GlobalPara.g_MCC1410Para.HolePosA[1],
                    GlobalPara.g_MCC1410Para.BeginSpeed,
                    GlobalPara.g_MCC1410Para.DrvSpeed,
                    GlobalPara.g_MCC1410Para.AccTime);
                }
                   

                
                while (MCC1410.YK_check_done(GlobalPara.g_MCC1410Para.AxisNum) == 0) //0为正在运行
                {
                    Thread.Sleep(500);
                    timeout += 1;
                    if (timeout >= 240) //2分钟
                    {
                        MessageBox.Show("切换第一孔超时");
                        return false;
                    }
                }
                SetStatusMsg("回零完成", GlobalPara.COLOR_WORK);
                return true;
            }
            catch { }
            return false;
        }
        /// <summary>
        /// 切换孔径，并压紧，或松开,true压紧，false松开
        /// </summary>
        /// <param name="bOn"></param>
        /// <returns></returns>
        private bool YK_LoadHole(bool bOn)
        {
            try
            {
                //打开泄压气缸
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.XieYaIONum, 1);
                Thread.Sleep(1000);
                //打开压紧气缸
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.YaJinIONum, 1);
                Thread.Sleep(1000);
                //if (MCC1410.YK_in_bit(GlobalPara.g_MCC1410Para.HouTuiDaoWeiB) == 1)
                //{
                //    MessageBox.Show("转盘没有后退到位，取消回零动作，请检查供气是否正常");
                //    return false;
                //}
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
                if (GlobalPara.g_tpRecHead.BoxID == "B")
                {
                    //旋转到指定孔径，走绝对位置，梯形加速度
                    MCC1410.YK_start_ta_move(GlobalPara.g_MCC1410Para.AxisNum,
                    GlobalPara.g_MCC1410Para.HolePosB[GlobalPara.g_tpControlInfo.nCurHole],
                    GlobalPara.g_MCC1410Para.BeginSpeed,
                    GlobalPara.g_MCC1410Para.DrvSpeed,
                    GlobalPara.g_MCC1410Para.AccTime);
                }
                else
                {
                    //旋转到指定孔径，走绝对位置，梯形加速度
                    MCC1410.YK_start_ta_move(GlobalPara.g_MCC1410Para.AxisNum,
                    GlobalPara.g_MCC1410Para.HolePosA[GlobalPara.g_tpControlInfo.nCurHole],
                    GlobalPara.g_MCC1410Para.BeginSpeed,
                    GlobalPara.g_MCC1410Para.DrvSpeed,
                    GlobalPara.g_MCC1410Para.AccTime);
                }

                int timeout = 0;
                while (MCC1410.YK_check_done(GlobalPara.g_MCC1410Para.AxisNum) == 0) //0为正在运行
                {
                    Thread.Sleep(500);
                    timeout += 1;
                    if (timeout >= 120) //1分钟
                    {
                        SetStatusMsg("切换孔"+GlobalPara.g_tpControlInfo.nCurHole.ToString() +"超时", Color.Red);
                        return false;
                    }
                }
                if (bOn)
                {
                    //关闭泄压气缸
                    MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.XieYaIONum, 0);                   
                    //关闭压紧气缸
                    MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.YaJinIONum, 0);
                    Thread.Sleep(1000);
                }
                return true;
            }
            catch { }

            return false;
        }

        /// <summary>
        /// 开关吸尘器电源
        /// </summary>
        /// <param name="bOn"></param>
        /// <returns></returns>
        private bool YK_PowerOnOffCleaner(bool bOn)
        {
            try
            {
                if (bOn)
                {
                    if (m_IsDC)
                    {
                        //关闭AC电源
                        MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.ACIONum, 1);
                        if(GlobalPara.g_PowerSet.UseDCPower==1)
                        {
                            if (!GlobalPara.DCPower.SetTargetVol(GlobalPara.spDCPower, GlobalPara.g_PowerSet.DCVDecimalPlaces, (float)GlobalPara.g_tpProgram.VoltSpec + GlobalPara.g_PowerSet.DCVCompensation))
                            {
                                SetStatusMsg("设定直流电源电压失败", Color.Red);
                                return false;
                            }
                            Thread.Sleep(50);
                            if (!GlobalPara.DCPower.PowerOutPut(GlobalPara.spDCPower, true))
                            {
                                SetStatusMsg("直流电源上电失败", Color.Red);
                                return false;
                            }
                        }                       
                        //打开DC供电
                        MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.DCIONum, 0);
                    }
                    else
                    {
                        if (GlobalPara.g_PowerSet.UseDCPower == 1)
                        {
                            if (!GlobalPara.DCPower.PowerOutPut(GlobalPara.spDCPower, false)) return false;
                        }                           
                        //关闭DC供电
                        MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.DCIONum, 1);
                        //打开AC供电
                        MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.ACIONum, 0);
                    }
                    Thread.Sleep(2000); //等待500毫秒，电压升下来之后再读
                    GlobalPara.ElectricDev.ReadElecPara(GlobalPara.spQZ871, ref GlobalPara.g_tpZW3414DVals);
                    if (GlobalPara.g_tpZW3414DVals.Volt < 1)
                    {
                        DialogResult dr = MessageBox.Show(this, "电源上电失败，请检查交直流档位是否在直流位置，\r\n确认档位正确后，请单击“OK”继续测试，否则单击“Cancel”停止测试。", "上电失败提示", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                        if (dr == DialogResult.OK)
                        {
                            GlobalPara.ElectricDev.ReadElecPara(GlobalPara.spQZ871, ref GlobalPara.g_tpZW3414DVals);
                            if (GlobalPara.g_tpZW3414DVals.Volt < 1)
                            {
                                MessageBox.Show("电源上电失败，测试停止，请确认电源无误后，再重新测试");
                                return false;
                            }
                            else
                            {
                                return true;
                            }

                        }
                        else
                        {
                            return false;
                        }
                    }

                }
                else
                {
                    if (m_IsDC)
                    {                       
                        //关闭DC供电
                        MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.DCIONum, 1);
                    }
                    else
                    {                        
                        //关闭AC供电
                        MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.ACIONum, 1);
                    }
                }

                return true;
            }
            catch { }
            return false;
        }

        #endregion
        /// <summary>
        /// 切换欧美标孔板尺寸显示及窗体标题显示
        /// </summary>
        private void InitCheckboxText()
        {
            
            if (GlobalPara.g_tpRecHead.BoxID == "A")
            {
                for (int i = 1; i < GlobalPara.g_tpHole.Length; i++)
                {
                    _listcbox[i - 1].Text = GlobalPara.g_tpHole[i].HoleSize.ToString("0.000") + "inch";
                    _listcbox[i - 1].Visible = true;
                    _listcbox[i - 1].ForeColor = Color.White;
                }

                this.Text += "--美标";
                this.dataGridView1.Columns[0].HeaderText = "孔径Diameter\r\n(In.)";  //孔径尺寸单位改变
                this.dataGridView1.Columns[4].HeaderText = "修正真空度Vacuum\r\n(h,In.H2O)";  //真空度单位
                this.dataGridView1.Columns[5].HeaderText = "流量Airflow\r\n(Q,CFM)";  //流量单位
                this.dataGridView1.Columns[6].HeaderText = "吸入功率\r\nSuctionPower\r\n(P2,AW)";  
                this.dataGridView1.Columns[8].HeaderText = "温度Temperature\r\n(tm,℉)";  //温度单位
                //Atmosphere (Pm, kPa)
                this.dataGridView1.Columns[10].HeaderText = "大气压力Atmosphere\r\n(Pm, In.Hg)";  //大气压力单位
                label14.Text = "℉";
                this.dataGridView1.Columns[17].HeaderText = "实测真空度Vacuum\r\n(hm,In.H2O)";  //真空度单位
                
                //radioUnitm3min.Checked = true;
                panel3.Enabled = false;
                //GlobalPara.PresureDev.SwitchUnit(GlobalPara.spCONST218, "INH2O");
            }
            else
            {                
                //cb50.Text = "50mm";
                //cb40.Text = "40mm";
                //cb30.Text = "30mm";
                //cb23.Text = "23mm";
                //cb19.Text = "19mm";
                //cb16.Text = "16mm";
                //cb13.Text = "13mm";
                //cb10.Text = "10mm";
                //cb6_5.Text = "6.5mm";
                //cb0.Text = "0mm";
                for (int i = 1; i < GlobalPara.g_tpHole.Length; i++)
                {
                    _listcbox[i - 1].Text = GlobalPara.g_tpHole[i].HoleSize.ToString() + "mm";
                    _listcbox[i - 1].Visible = true;
                    _listcbox[i - 1].ForeColor = Color.White;
                }

                this.Text += "--欧标";
                this.dataGridView1.Columns[0].HeaderText = "孔径Diameter\r\n(mm)";  //孔径尺寸单位改变
                this.dataGridView1.Columns[4].HeaderText = "修正真空度Vacuum\r\n(h,kPa)";  //真空度单位
                this.dataGridView1.Columns[5].HeaderText = "流量Airflow\r\n(Q,L/s)";  //流量单位
                this.dataGridView1.Columns[6].HeaderText = "吸入功率\r\nSuctionPower\r\n(P2,W)";
                this.dataGridView1.Columns[8].HeaderText = "温度Temperature\r\n(tm,℃)";  //温度单位
                this.dataGridView1.Columns[10].HeaderText = "大气压力Atmosphere\r\n(Pm, kPa)";  //大气压力单位
                this.dataGridView1.Columns[17].HeaderText = "实测真空度Vacuum\r\n(hm,kPa)";  //真空度单位
               // GlobalPara.PresureDev.SwitchUnit(GlobalPara.spCONST218, "kPa");
                label14.Text = "℃";
            }

        }
        /// <summary>
        /// 修改界面可修改数据文本框背景颜色
        /// </summary>
        private void InittxtColor()
        {
            //Color clr = skinFramework.GetColor(XtremeSkinFramework.XTPColorManagerColor.STDCOLOR_INFOBK);
            //txtOpenOriTime.BackColor = clr;
            //txtWarmUpTime.BackColor = clr;
            //txtTestTime.BackColor = clr;
            //txtRateVol.BackColor = clr;
            //clr = skinFramework.GetColor(XtremeSkinFramework.XTPColorManagerColor.STDCOLOR_INFOBK);
            //txtRemark.BackColor = clr;
            //txtProductModel.BackColor = clr;
            //txtProductName.BackColor = clr;
            
        }
        private void TimerTest_Tick(object sender, EventArgs e)
        {
            //Console.WriteLine(DateTime.Now.ToString() + ":" + iTestTimerLock + ":" + GlobalPara.g_tpControlInfo.StableDelay.ToString());
            Console.WriteLine("Go To Tick");
            if (Interlocked.Exchange(ref iTestTimerLock, 1) == 0)  //防止重入
            {
                //Console.WriteLine("Tick Inner g_tphole IsEnanle:" + GlobalPara.g_tpHole[GlobalPara.g_tpControlInfo.nCurHole].IsEnable);
                //if(!m_TestModeManual)
                //{
                timerElec.Enabled = false;
                    //#region 自动模式
                    try
                    {
                        if (GlobalPara.g_tpHole[GlobalPara.g_tpControlInfo.nCurHole].IsEnable)
                        {
                            Console.WriteLine("Tick Inner g_tphole IsEnanle:true" + GlobalPara.g_tpControlInfo.nCurStep);
                            switch (GlobalPara.g_tpControlInfo.nCurStep)
                            {
                                case STEP_WARMUP:
                                    GlobalPara.g_tpControlInfo.WarmUpTime += TimerTest.Interval / 1000.0;
                                    if (GlobalPara.g_tpControlInfo.WarmUpTime >= GlobalPara.g_tpProgram.WarmUpTime)
                                    {
                                        GlobalPara.g_tpControlInfo.nCurStep = STEP_LOAD;
                                        GlobalPara.g_tpControlInfo.WarmUpTime = 0;
                                    }
                                    SetStatusMsg("Warm up:" + GlobalPara.g_tpControlInfo.WarmUpTime.ToString() + " s", GlobalPara.COLOR_WORK);
                                    //SetStatusMsg("Warm up...", GlobalPara.COLOR_WORK);
                                    break;
                                case STEP_LOAD:
                                    //do nothing
                                    break;
                                case STEP_LOADFORSTABLE:
                                    GlobalPara.g_tpControlInfo.StableDelay += TimerTest.Interval / 1000.0;
                                    if (GlobalPara.g_tpControlInfo.nCurHole != (GlobalPara.g_tpHole.Length - 1)) //如果不是最后一个孔20260602,特意为手动真包电池款测试修改
                                    {
                                        if (GlobalPara.g_tpControlInfo.StableDelay >= GlobalPara.g_tpProgram.TestTime)
                                        {
                                            GlobalPara.g_tpControlInfo.nCurStep = STEP_READ;
                                            GlobalPara.g_tpControlInfo.StableDelay = 0;
                                        }
                                    }
                                    else
                                    {
                                        if (GlobalPara.g_tpControlInfo.StableDelay >= GlobalPara.g_tpProgram.TestTime0)
                                        {
                                            GlobalPara.g_tpControlInfo.nCurStep = STEP_READ;
                                            GlobalPara.g_tpControlInfo.StableDelay = 0;
                                        }
                                    }

                                    //SetStatusMsg("Wait for stable...", GlobalPara.COLOR_WORK);
                                    SetStatusMsg("Wait for stable:" + GlobalPara.g_tpControlInfo.StableDelay.ToString() + " s", GlobalPara.COLOR_WORK);
                                    Console.WriteLine("Wait for stable:" + GlobalPara.g_tpControlInfo.StableDelay.ToString() + " s");
                                    break;
                                case STEP_READ:
                                    //DO NOTHING
                                    break;
                                case STEP_UNLOAD:
                                    break;
                                case STEP_SWITCHHOLE:
                                    break;
                                case STEP_SWITCHSTABLE:
                                    GlobalPara.g_tpControlInfo.SwitchDelay += TimerTest.Interval / 1000.0;
                                    if (GlobalPara.g_tpControlInfo.SwitchDelay >= GlobalPara.g_tpProgram.OpenOriTime)
                                    {
                                        GlobalPara.g_tpControlInfo.nCurStep = STEP_LOAD;
                                        GlobalPara.g_tpControlInfo.SwitchDelay = 0;
                                    }
                                    SetStatusMsg("Switching:" + GlobalPara.g_tpControlInfo.SwitchDelay.ToString() + " s", GlobalPara.COLOR_WORK);
                                    //SetStatusMsg("Switching...", GlobalPara.COLOR_WORK);
                                    break;
                                case STEP_FAIL:
                                    break;
                                case STEP_PASS:
                                    break;
                                default:
                                    break;
                            }
                        }
                        else
                        {
                            //GlobalPara.Delay(10);
                        }
                        if (m_bTimerDeny)
                        {
                            return;
                        }
                        m_bTimerDeny = true;
                        if (GlobalPara.g_tpHole[GlobalPara.g_tpControlInfo.nCurHole].IsEnable)
                        {
                            switch (GlobalPara.g_tpControlInfo.nCurStep)
                            {
                                case STEP_WARMUP:
                                    break;
                                case STEP_LOAD:
                                    SetStatusMsg("Load orifice:" + GlobalPara.g_tpControlInfo.nCurHole.ToString() + ",Size:" + GlobalPara.g_tpHole[GlobalPara.g_tpControlInfo.nCurHole].HoleSize.ToString(), GlobalPara.COLOR_WORK);
                                    if (!YK_LoadHole(true))
                                    {
                                        GlobalPara.g_tpControlInfo.nCurStep = STEP_FAIL;
                                        //MessageBox.Show("1");
                                        GlobalPara.SaveFailLog("Load hole error");

                                    }
                                    else
                                    {
                                        GlobalPara.g_tpControlInfo.nCurStep = STEP_LOADFORSTABLE;
                                    }
                                    break;
                                case STEP_LOADFORSTABLE:
                                    //持续读取负压值，并显示在数据曲线上
                                    //SetStatusMsg("ReadVacuum...", GlobalPara.COLOR_WORK);
                                    if (!ReadVacuum())
                                    {
                                        GlobalPara.g_tpControlInfo.nCurStep = STEP_FAIL;
                                        //MessageBox.Show("2");
                                        GlobalPara.SaveFailLog("Read Vacuum error");
                                    }
                                    //txtVacuum.Text =Math.Round( GlobalPara.g_tpRecDetail[GlobalPara.g_tpControlInfo.nCurHole].TestH,2).ToString();
                                    break;
                                case STEP_READ:
                                    GlobalPara.g_tpControlInfo.ReadCount += 1;
                                    SetStatusMsg("Readdatas...", GlobalPara.COLOR_WORK);
                                    if (!ReadDatas())
                                    {
                                       // GlobalPara.g_tpControlInfo.nCurStep = STEP_FAIL;
                                        //MessageBox.Show("3");
                                        GlobalPara.SaveFailLog("Read H & Power error");
                                    }
                                    else
                                    {
                                        if (GlobalPara.g_tpControlInfo.ReadCount >= GlobalPara.g_tpProgram.ReadCount)
                                        {
                                            if (!ReadCTM(GlobalPara.g_tpControlInfo.nCurHole))
                                            {
                                                GlobalPara.g_tpControlInfo.nCurStep = STEP_FAIL;                                               
                                                GlobalPara.SaveFailLog("Read Temperature error");
                                            }
                                            else
                                            {
                                                //ReadRPM()  读取转速
                                                GetAverageTestHandP(GlobalPara.g_tpControlInfo.nCurHole);
                                                ComputerData(GlobalPara.g_tpControlInfo.nCurHole);
                                                ShowDataInDataGridView(GlobalPara.g_tpControlInfo.nCurHole);
                                                GlobalPara.g_tpControlInfo.ReadCount = 0;
                                                GlobalPara.g_tpControlInfo.nCurStep = STEP_UNLOAD;
                                                if (!InsertDetail(GlobalPara.g_tpControlInfo.nCurHole))       //暂时先取消数据传入MySQL   Celia    2018-10-22
                                                {
                                                    //GlobalPara.g_tpControlInfo.nCurStep = STEP_FAIL;                                                   
                                                    GlobalPara.SaveFailLog("Insert detail data error!");
                                                }
                                            }
                                        }
                                    }
                                    break;
                                case STEP_UNLOAD:
                                    if (!YK_LoadHole(false))
                                    {
                                        GlobalPara.g_tpControlInfo.nCurStep = STEP_FAIL;                                        
                                        GlobalPara.SaveFailLog("Load Hole Error!");
                                    }
                                    else
                                    {
                                        Thread.Sleep(1000);
                                        GlobalPara.g_tpControlInfo.nCurStep = STEP_SWITCHHOLE;
                                    }
                                    break;
                                case STEP_SWITCHHOLE:

                                    GlobalPara.g_tpControlInfo.nCurStep = STEP_SWITCHSTABLE;
                                    GlobalPara.g_tpControlInfo.nCurHole += 1;
                                    //HolesCfg.cfg文件中孔径配置，n个孔加上第一个0只能写n+1个，写多将出错

                                    if (GlobalPara.g_tpControlInfo.nCurHole > (GlobalPara.g_tpHole.Length-1))
                                    {
                                        GlobalPara.g_tpControlInfo.nCurStep = STEP_PASS;
                                        if (GlobalPara.g_tpProgram.UseMaxRecord)
                                        {
                                            if (!AirParaCompute.ComputeRecordMaxValues(ref_db, GlobalPara.g_tpRecHead.RecID))
                                            {
                                                MessageBox.Show("计算最大值失败，请手动计算.");
                                                GlobalPara.SaveFailLog("计算最大值失败");
                                            }
                                        }
                                        else
                                        {
                                            if (!AirParaCompute.ComputeMaxValues(ref_db, GlobalPara.g_tpRecHead.RecID))
                                            {
                                                MessageBox.Show("计算最大值失败，请手动计算.");
                                                GlobalPara.SaveFailLog("计算最大值失败");
                                            }
                                        }
                                   
                                        ShowMaxDataInDataGridView();
                                        TimerTest.Enabled = false;
                                        StopTest(STOPMODE_NORMAL);
                                    }

                                    break;
                                case STEP_SWITCHSTABLE:
                                    //if (!R4I4D_SwitchHole())
                                    //{
                                    //    GlobalPara.g_tpControlInfo.nCurStep = STEP_FAIL;
                                    //}
                                    //else
                                    //{
                                    //    GlobalPara.g_tpControlInfo.nCurHole += 1;
                                    //    //此项目AB箱均是10孔
                                    //    if ((GlobalPara.g_tpControlInfo.nCurHole > 10 && GlobalPara.g_tpRecHead.BoxID.Equals("B")) || (GlobalPara.g_tpControlInfo.nCurHole > 10 && GlobalPara.g_tpRecHead.BoxID.Equals("A")))
                                    //    {
                                    //        GlobalPara.g_tpControlInfo.nCurStep = STEP_PASS;
                                    //        TimerTest.Enabled = false;
                                    //        StopTest(STOPMODE_NORMAL);
                                    //    }

                                    //}
                                break;
                                case STEP_FAIL:
                                    TimerTest.Enabled = false;
                                    StopTest(STOPMODE_FAIL);
                                    break;
                                case STEP_PASS:
                                    TimerTest.Enabled = false;
                                    StopTest(STOPMODE_NORMAL);
                                    break;
                            }
                        }
                        else
                        {
                            //切换下一个孔

                            if (!YK_LoadHole(false))
                            {
                                GlobalPara.g_tpControlInfo.nCurStep = STEP_FAIL;
                            }
                            else
                            {
                                GlobalPara.g_tpControlInfo.nCurHole += 1;
                            int holenum = GlobalPara.g_tpHole.Length - 1;
                               
                                if (GlobalPara.g_tpControlInfo.nCurHole > holenum )
                                {
                                    GlobalPara.g_tpControlInfo.nCurStep = STEP_PASS;
                                    TimerTest.Enabled = false;
                                    StopTest(STOPMODE_NORMAL);
                                }

                            }
                        }
                        m_bTimerDeny = false;
                    }
                    catch (Exception ex)
                    {
                        StopTest(STOPMODE_FAIL);
                        MessageBox.Show("TimerTest_Tick:" + ex.ToString());
                        GlobalPara.SaveFailLog("TimerTest_Tick:" + ex.ToString());
                    }
                    //#endregion
                //}
                //else
                //{
                //    #region 手动模式

                //    #endregion
                //}

                    Console.WriteLine("iTestTimerLock=0");
                Interlocked.Exchange(ref iTestTimerLock, 0);
            }
        }


        private bool ShowMaxDataInDataGridView()
        {
            /*
            HoleSize double(5,2) 
            TestVolt double(5,2) 
            TestCurrent double(5,2) 
            TestPower double(6,2) 
            TestH double(5,2) 
            TestQ double(5,2) 
            TestP2 double(5,2) 
            TestEta double(5,2) 
            RoomTemp double(5,2) 
            RoomHumi double(5,2) 
            RoomPress double(5,2) 
            RateVoltage double(5,2) 
            VoltageOffset double(5,2) 
            VrvVm double(5,2) 
            CorrectTestPower double(10,2) 
            P_RH double(5,2) 
            Dm double(5,2) 
            CorrectH double(5,2) 
            RPM
             */
            string strSql = "select max(TestVolt),max(TestCurrent),max(TestPower),max(TestH),max(TestQ),max(TestP2),max(TestEta),max(RoomTemp),"+
            "max(RoomHumi),max(RoomPress),max(RateVoltage),max(ABS(VoltageOffset)),max(VrvVm),max(CorrectTestPower),max(P_RH),max(Dm),max(CorrectH),max(RPM) from aprecdetail where RecID='" + GlobalPara.g_tpRecHead.RecID + "'";
         
            if (!ref_db.ExecuteDataSet(strSql))
            {
                SetStatusMsg("查询最大值出错", GlobalPara.COLOR_FAIL);
                return false;
            }
            if (ref_db.dataSet.Tables.Count <= 0)
            {
                SetStatusMsg("没有数据记录，无最大值", GlobalPara.COLOR_FAIL);
                return false;
            }
            System.Data.DataTable table = ref_db.dataSet.Tables[0].Copy();

            int index = this.dataGridView1.Rows.Add();
            this.dataGridView1.Rows[index].Cells[0].Value = "Max";
            
            this.dataGridView1.Rows[index].Cells[1].Value =((double)table.Rows[0][0]).ToString("0.0");
            this.dataGridView1.Rows[index].Cells[2].Value = ((double)table.Rows[0][1]).ToString("0.00");
            this.dataGridView1.Rows[index].Cells[3].Value = ((double)table.Rows[0][2]).ToString("0.0");
            this.dataGridView1.Rows[index].Cells[4].Value = ((double)table.Rows[0][3]).ToString("0.00");
            this.dataGridView1.Rows[index].Cells[5].Value = ((double)table.Rows[0][4]).ToString("0.00");
            this.dataGridView1.Rows[index].Cells[6].Value = ((double)table.Rows[0][5]).ToString("0.00");
            this.dataGridView1.Rows[index].Cells[7].Value = ((double)table.Rows[0][6]).ToString("0.00");
            this.dataGridView1.Rows[index].Cells[8].Value = ((double)table.Rows[0][7]).ToString("0.0");
            this.dataGridView1.Rows[index].Cells[9].Value = ((double)table.Rows[0][8]).ToString("0.0");
            this.dataGridView1.Rows[index].Cells[10].Value = ((double)table.Rows[0][9]).ToString("0.0");
            this.dataGridView1.Rows[index].Cells[11].Value = ((double)table.Rows[0][10]).ToString("0.0");
            this.dataGridView1.Rows[index].Cells[12].Value = ((double)table.Rows[0][11]).ToString("0.0");
            this.dataGridView1.Rows[index].Cells[13].Value = ((double)table.Rows[0][12]).ToString("0.00");
            this.dataGridView1.Rows[index].Cells[14].Value = ((double)table.Rows[0][13]).ToString("0.0");
            this.dataGridView1.Rows[index].Cells[15].Value = ((double)table.Rows[0][14]).ToString("0.0000");
            this.dataGridView1.Rows[index].Cells[16].Value = ((double)table.Rows[0][15]).ToString("0.00");
            this.dataGridView1.Rows[index].Cells[17].Value = ((double)table.Rows[0][16]).ToString("0.00");
            this.dataGridView1.Rows[index].Cells[18].Value = table.Rows[0][17];

            return true;
            
        }
        /// <summary>
        /// 将数据显示在DataGridView
        /// </summary>
        /// <param name="nHoleid"></param>
        private void ShowDataInDataGridView(int nHoleid)
        {            
            int index = this.dataGridView1.Rows.Add();
            this.dataGridView1.Rows[index].Cells[0].Value = GlobalPara.g_tpRecDetail[nHoleid].HoleSize;
            
            this.dataGridView1.Rows[index].Cells[1].Value = GlobalPara.g_tpRecDetail[nHoleid].TestVolt.ToString("0.0"); 
            this.dataGridView1.Rows[index].Cells[2].Value = GlobalPara.g_tpRecDetail[nHoleid].TestCurrent.ToString("0.00");
            this.dataGridView1.Rows[index].Cells[3].Value = GlobalPara.g_tpRecDetail[nHoleid].TestPower.ToString("0.0");
            this.dataGridView1.Rows[index].Cells[4].Value = (GlobalPara.g_tpRecDetail[nHoleid].TestH).ToString("0.00");
            //this.dataGridView1.Rows[index].Cells[4].Value = (GlobalPara.g_tpRecDetail[nHoleid].TestH / 4.018622).ToString("0.0");
            GlobalPara.g_tpRecDetail[nHoleid].TestQ = GlobalPara.g_tpRecDetail[nHoleid].TestQ * GlobalPara.g_tpProgram.singleUnit;
            this.dataGridView1.Rows[index].Cells[5].Value = GlobalPara.g_tpRecDetail[nHoleid].TestQ.ToString("0.00");
            this.dataGridView1.Rows[index].Cells[6].Value = GlobalPara.g_tpRecDetail[nHoleid].TestP2.ToString("0.00");
            this.dataGridView1.Rows[index].Cells[7].Value = GlobalPara.g_tpRecDetail[nHoleid].TestEta.ToString("0.0");
            this.dataGridView1.Rows[index].Cells[8].Value = GlobalPara.g_tpRecDetail[nHoleid].RoomTemp.ToString("0.0");
            this.dataGridView1.Rows[index].Cells[9].Value = GlobalPara.g_tpRecDetail[nHoleid].RoomHumi.ToString("0.0");
            this.dataGridView1.Rows[index].Cells[10].Value = GlobalPara.g_tpRecDetail[nHoleid].RoomPress.ToString("0.0");
            this.dataGridView1.Rows[index].Cells[11].Value = GlobalPara.g_tpRecDetail[nHoleid].RateVoltage.ToString("0.0");
            this.dataGridView1.Rows[index].Cells[12].Value = GlobalPara.g_tpRecDetail[nHoleid].VoltageOffset.ToString("0.0");
            this.dataGridView1.Rows[index].Cells[13].Value = GlobalPara.g_tpRecDetail[nHoleid].VrvVm.ToString("0.000");
            this.dataGridView1.Rows[index].Cells[14].Value = GlobalPara.g_tpRecDetail[nHoleid].CorrectTestPower.ToString("0.0");
            this.dataGridView1.Rows[index].Cells[15].Value = GlobalPara.g_tpRecDetail[nHoleid].P_RH.ToString("0.0000");
            this.dataGridView1.Rows[index].Cells[16].Value = GlobalPara.g_tpRecDetail[nHoleid].Dm.ToString("0.00");
            this.dataGridView1.Rows[index].Cells[17].Value = GlobalPara.g_tpRecDetail[nHoleid].CorrectH.ToString("0.00");
            this.dataGridView1.Rows[index].Cells[18].Value = GlobalPara.g_tpRecDetail[nHoleid].RPM;

        }
        /// <summary>
        /// 将错误记录写进log文档和数据库
        /// </summary>
        /// <param name="strReason">错误原因字符串</param>
        /// <returns></returns>
        private bool InsertLog(string strReason)
        {           
            GlobalPara.SaveFailLog(System.DateTime.Now.ToLongTimeString() +":" + strReason); //保存到文档

            string strSql = "Insert into APLog ( RecID,HoleID,FailReason) values ('"+ GlobalPara.g_tpRecHead.RecID +"','"
                + GlobalPara.g_tpControlInfo.nCurHole.ToString() +"','" + strReason + "')";
            if( ref_db.ExecuteNonQuery(strSql)==-1)  //保存到数据库
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// 将测试数据存入数据库,未完善
        /// </summary>
        /// <param name="nHoleid">孔径编号</param>
        /// <returns></returns>
        private bool InsertDetail(int nHoleid)
        {
            /*
            RecID char(20) PK 
            HoleID int(2) PK 
            HoleSize double(5,2) 
            TestVolt double(5,2) 
            TestCurrent double(5,2) 
            TestPower double(6,2) 
            TestH double(5,2) 
            TestQ double(5,2) 
            TestP2 double(5,2) 
            TestEta double(5,2) 
            RoomTemp double(5,2) 
            RoomHumi double(5,2) 
            RoomPress double(5,2) 
            RateVoltage double(5,2) 
            VoltageOffset double(5,2) 
            VrvVm double(5,2) 
            CorrectTestPower double(10,2) 
            P_RH double(5,2) 
            Dm double(5,2) 
            CorrectH double(5,2) 
            RPM int(255) UN 
            AddDate
             */
            //此数据库还没加入本套界面所有的参数，待数据库更新后，此sql语句也要更新20171201
            string strSql ="INSERT INTO APRecDetail (RecID,HoleID,HoleSize,TestVolt,TestCurrent,TestPower," +
                            "TestH,TestQ,TestP2,TestEta,RoomTemp,RoomHumi,RoomPress,RateVoltage,VoltageOffset,VrvVm,CorrectTestPower,P_RH,Dm,CorrectH,RPM ) ";
            strSql += " values('"+GlobalPara.g_tpRecHead.RecID +"','"+ nHoleid.ToString() +"','"+GlobalPara.g_tpHole[nHoleid].HoleSize.ToString() +"','"+Math.Round( GlobalPara.g_tpRecDetail[nHoleid].TestVolt,1).ToString() +
                      "','" +Math.Round( GlobalPara.g_tpRecDetail[nHoleid].TestCurrent,2).ToString() + "','" +Math.Round( GlobalPara.g_tpRecDetail[nHoleid].TestPower,1).ToString() + "','" +Math.Round( GlobalPara.g_tpRecDetail[nHoleid].TestH,2).ToString() +
                      "','" + Math.Round(GlobalPara.g_tpRecDetail[nHoleid].TestQ,2).ToString() + "','" + Math.Round(GlobalPara.g_tpRecDetail[nHoleid].TestP2,2).ToString() + "','" + Math.Round(GlobalPara.g_tpRecDetail[nHoleid].TestEta,2).ToString() + "','" +Math.Round( GlobalPara.g_tpRecDetail[nHoleid].RoomTemp,1).ToString() +
                      "','" + Math.Round(GlobalPara.g_tpRecDetail[nHoleid].RoomHumi,1).ToString() + "','" + Math.Round(GlobalPara.g_tpRecDetail[nHoleid].RoomPress,1).ToString() + "','" + Math.Round(GlobalPara.g_tpRecDetail[nHoleid].RateVoltage,1).ToString() + "','" + Math.Round(GlobalPara.g_tpRecDetail[nHoleid].VoltageOffset,1).ToString() +
                      "','" + Math.Round(GlobalPara.g_tpRecDetail[nHoleid].VrvVm,2).ToString() + "','" + Math.Round(GlobalPara.g_tpRecDetail[nHoleid].CorrectTestPower,1).ToString() + "','" + Math.Round(GlobalPara.g_tpRecDetail[nHoleid].P_RH,4).ToString() + "','" + Math.Round(GlobalPara.g_tpRecDetail[nHoleid].Dm,2).ToString() +
                      "','" + Math.Round(GlobalPara.g_tpRecDetail[nHoleid].CorrectH,2).ToString() + "','" + GlobalPara.g_tpRecDetail[nHoleid].RPM.ToString() + "')";
            if (ref_db.ExecuteNonQuery(strSql) == -1)  //保存到数据库
            {
                SetStatusMsg("保存数据详细记录出错", GlobalPara.COLOR_FAIL);
                return false;
            }

            return true;
        }
        /// <summary>
        /// 将数据记录的表头数据存入数据库
        /// </summary>
        /// <returns></returns>
        private bool InsertHead()  //未修改
        {
            string UnitL = "0";
            if(GlobalPara.g_tpProgram.isUnitL)
            {
                UnitL = "0";
            }
            else
            {
                UnitL = "1";
            }
            string strSql = "INSERT INTO APRecHead (RecID,ProductName,MotorModel,ProductModel,RateVol,Frequency,Atmosphere,TestTimes,WarmUpTime,OpenOriTime,MaxP2Cal,MaxFlowCal,Remark,UnitL) values('"
                           + GlobalPara.g_tpRecHead.RecID + "','" + GlobalPara.g_tpRecHead.ProductName + "','" + GlobalPara.g_tpRecHead.MotorModel + "','" + GlobalPara.g_tpRecHead.ProductModel + "','"
                           + GlobalPara.g_tpProgram.VoltSpec.ToString() + "','" + this.txtFrequency.Text +"','" + this.txtAtmosphere.Text + "','" + this.txtTestTime.Text + "','"
                           + this.txtWarmUpTime.Text + "','" + this.txtOpenOriTime.Text + "','" +GlobalPara.g_tpRecHead.MaxP2Cal.ToString() + "','" 
                           + GlobalPara.g_tpRecHead.MaxFlowCal.ToString() + "','" + GlobalPara.g_tpRecHead.Remark +"','"+UnitL+ "')";
           
            if(ref_db.ExecuteNonQuery(strSql)==-1)
           {
               SetStatusMsg("保存数据表头出错", GlobalPara.COLOR_FAIL);
               return false;
           }
            return true;
        }

        /// <summary>
        /// 计算出各项数据
        /// </summary>
        /// <param name="nHoleid"></param>
        /// <returns></returns>
        private bool ComputerData(int nHoleid)
        {
            try
            {
                if(GlobalPara.g_tpRecHead.BoxID=="B")  //=B，欧标
                {
                    AirParaCompute.ComputeIEC(nHoleid);
                }
                else  //美标
                {
                    AirParaCompute.ComputeASTM(nHoleid);
                }

            }
            catch(Exception ex)
            {
                MessageBox.Show("ComputerData:" + ex.ToString());
            }

            return true;
        }
        /// <summary>
        /// 读取温湿度值
        /// </summary>
        /// <param name="nCruHole">当前孔径尺寸</param>
        /// <returns></returns>
        private bool ReadCTM(int nCruHole)
        {
            int nRetry = 0;
            Re_Read:
            if (!GlobalPara.TempHumiDev.ReadValue(GlobalPara.spBDSWL,ref GlobalPara.g_tpDWSPT5WVal))
            {
                if(nRetry<2)
                {
                    nRetry += 1;
                    goto Re_Read;
                }
                GlobalPara.g_tpRecDetail[nCruHole].RoomTemp=20;
                GlobalPara.g_tpRecDetail[nCruHole].RoomHumi=60;
                GlobalPara.g_tpRecDetail[nCruHole].RoomPress = 101.3;
            }
            else
            {
                GlobalPara.g_tpRecDetail[nCruHole].RoomTemp = GlobalPara.g_tpDWSPT5WVal.Temperature;
                GlobalPara.g_tpRecDetail[nCruHole].RoomHumi = GlobalPara.g_tpDWSPT5WVal.Humidity;
                GlobalPara.g_tpRecDetail[nCruHole].RoomPress = GlobalPara.g_tpDWSPT5WVal.Atmo_Pressure;
                if (GlobalPara.g_tpRecDetail[nCruHole].RoomPress <= 95 || GlobalPara.g_tpRecDetail[nCruHole].RoomPress >= 107)
                {
                    GlobalPara.g_tpRecDetail[nCruHole].RoomPress = 101.3;
                }
                if(GlobalPara.g_tpRecDetail[nCruHole].RoomHumi>80 || GlobalPara.g_tpRecDetail[nCruHole].RoomHumi<10)
                {
                    GlobalPara.g_tpRecDetail[nCruHole].RoomHumi = 60;
                }
                if (GlobalPara.g_tpRecDetail[nCruHole].RoomTemp > 35 || GlobalPara.g_tpRecDetail[nCruHole].RoomTemp<5)
                {
                    GlobalPara.g_tpRecDetail[nCruHole].RoomTemp = 20;
                }
            }
            if(GlobalPara.g_tpRecHead.BoxID == "A")
            {
               
                this.txtTemperature.Text = Math.Round(GlobalPara.g_tpRecDetail[nCruHole].RoomTemp * 1.8 + 32, 1).ToString();
                this.txtHumidity.Text = Math.Round(GlobalPara.g_tpRecDetail[nCruHole].RoomHumi, 1).ToString();
                this.txtAtmosphere.Text = Math.Round(GlobalPara.g_tpRecDetail[nCruHole].RoomPress, 1).ToString();
            }
            else
            {

                this.txtTemperature.Text = Math.Round(GlobalPara.g_tpRecDetail[nCruHole].RoomTemp, 1).ToString();
                this.txtHumidity.Text = Math.Round(GlobalPara.g_tpRecDetail[nCruHole].RoomHumi, 1).ToString();
                this.txtAtmosphere.Text = Math.Round(GlobalPara.g_tpRecDetail[nCruHole].RoomPress, 1).ToString();
            }
            

            return true;
        }

        /// <summary>
        /// 求多次测试的平均值
        /// </summary>
        /// <param name="nHoleid"></param>
        private void GetAverageTestHandP(int nHoleid)
        {
            double dBufH = 0.0;
            double dBufP = 0.0;
            double dMaxH = GlobalPara.g_tpControlInfo.TestH[1];
            double dMinH = GlobalPara.g_tpControlInfo.TestH[1];
            double dMaxP = GlobalPara.g_tpControlInfo.TestP1[1];
            double dMinP = GlobalPara.g_tpControlInfo.TestP1[1];
            long dMaxRPM = GlobalPara.g_tpControlInfo.lngRPM[1];
            long dMinRPM = GlobalPara.g_tpControlInfo.lngRPM[1];

            long lngRPM = 0;
            for ( int nIndex = 1; nIndex <= GlobalPara.g_tpProgram.ReadCount; nIndex++)
            {
                //=============celia   2019-03-25   3次改为5次去掉最大值和最小值==============
                if (GlobalPara.g_tpProgram.ReadCount>3)
                {
                    if (GlobalPara.g_tpControlInfo.TestH[nIndex] > dMaxH)
                    {
                        dMaxH = GlobalPara.g_tpControlInfo.TestH[nIndex];
                    }
                    else if (GlobalPara.g_tpControlInfo.TestH[nIndex] < dMinH)
                    {
                        dMinH = GlobalPara.g_tpControlInfo.TestH[nIndex];
                    }
                    if (GlobalPara.g_tpControlInfo.TestP1[nIndex] > dMaxP)
                    {
                        dMaxP = GlobalPara.g_tpControlInfo.TestP1[nIndex];
                    }
                    else if (GlobalPara.g_tpControlInfo.TestP1[nIndex] < dMinP)
                    {
                        dMinP = GlobalPara.g_tpControlInfo.TestP1[nIndex];
                    }
                    if (GlobalPara.g_tpControlInfo.lngRPM[nIndex] > dMaxRPM)
                    {
                        dMaxRPM = GlobalPara.g_tpControlInfo.lngRPM[nIndex];
                    }
                    else if (GlobalPara.g_tpControlInfo.lngRPM[nIndex] < dMinRPM)
                    {
                        dMinRPM = GlobalPara.g_tpControlInfo.lngRPM[nIndex];
                    }
                }
                //==============================================================
                dBufH += GlobalPara.g_tpControlInfo.TestH[nIndex];
                dBufP += GlobalPara.g_tpControlInfo.TestP1[nIndex];
                lngRPM += GlobalPara.g_tpControlInfo.lngRPM[nIndex];
            }

            //=============celia   2019-03-25   3次改为5次去掉最大值和最小值==============
            if (GlobalPara.g_tpProgram.ReadCount > 3)
            {
                dBufH = dBufH - dMaxH - dMinH;
                dBufP = dBufP - dMaxP - dMinP;
                lngRPM = lngRPM - dMaxRPM - dMinRPM;
                GlobalPara.g_tpProgram.ReadCount = GlobalPara.g_tpProgram.ReadCount - 2;    //由于去掉了最大最小值两个数,所以-2
            }
            //============================================================================

            GlobalPara.g_tpRecDetail[nHoleid].TestH = dBufH / GlobalPara.g_tpProgram.ReadCount;
            GlobalPara.g_tpRecDetail[nHoleid].RPM=lngRPM/ GlobalPara.g_tpProgram.ReadCount;
            GlobalPara.g_tpRecDetail[nHoleid].RPM = GlobalPara.g_tpControlInfo.lngRPM[ GlobalPara.g_tpProgram.ReadCount];
            GlobalPara.g_tpRecDetail[nHoleid].TestPower = dBufP / GlobalPara.g_tpProgram.ReadCount;
            GlobalPara.g_tpRecDetail[nHoleid].TestCurrent = GlobalPara.g_tpZW3414DVals.Current;
            GlobalPara.g_tpRecDetail[nHoleid].TestVolt = GlobalPara.g_tpZW3414DVals.Volt;
            GlobalPara.g_tpRecDetail[nHoleid].TestFreq = GlobalPara.g_tpZW3414DVals.Freqency;
        }

        bool _IsFirstReadManualElec = true;

        /// <summary>
        /// 读取真空度，电参数
        /// </summary>
        /// <returns></returns>
        private bool ReadDatas()
        {
            if(!ReadVacuum())
            {
                return false;
            }
            GlobalPara.g_tpControlInfo.TestH[GlobalPara.g_tpControlInfo.ReadCount] = m_VacuumVal;
            this.txtVacuum.Text = Math.Round(GlobalPara.g_tpRecDetail[GlobalPara.g_tpControlInfo.nCurHole].TestH, 2).ToString();

            if(!m_TestModeManual)
            {
                if (!GlobalPara.ElectricDev.ReadElecPara(GlobalPara.spQZ871, ref GlobalPara.g_tpZW3414DVals))
                {
                    return false;
                }
            }
            else
            {
                if (_IsFirstReadManualElec)
                {
                    frmElecInput frmElec = new frmElecInput();  //(ref GlobalPara.g_tpZW3414DVals);

                    if (frmElec.ShowDialog() == DialogResult.Cancel)
                    {
                        return false;
                    }
                    _IsFirstReadManualElec = false;
                }                
            }            

            GlobalPara.g_tpControlInfo.TestP1[GlobalPara.g_tpControlInfo.ReadCount] = GlobalPara.g_tpZW3414DVals.Power;
            GlobalPara.g_tpControlInfo.lngRPM[GlobalPara.g_tpControlInfo.ReadCount] = m_intRPM;

            this.txtVoltage.Text = Math.Round(GlobalPara.g_tpZW3414DVals.Volt,1).ToString();
            this.txtCurrent.Text = Math.Round(GlobalPara.g_tpZW3414DVals.Current,2).ToString();
            if(!m_IsDC)
            {
                this.txtFrequency.Text = Math.Round(GlobalPara.g_tpZW3414DVals.Freqency, 1).ToString();
            }
            else
            {
                this.txtFrequency.Text = "0";
            }
            
            this.txtInPower.Text = Math.Round(GlobalPara.g_tpZW3414DVals.Power,1).ToString();
            

            return true;
        }
        /// <summary>
        /// 读取转速值
        /// </summary>
        /// <param name="uintRPM"></param>
        /// <returns></returns>
        private bool ReadRPM(ref UInt16 uintRPM)
        {
            if(GlobalPara.RPMDev==null)
            {
                uintRPM = 0;
                return true;
            }
            if (!GlobalPara.RPMDev.ReadOnePulse(GlobalPara.spSDD4040, 1, 1, ref uintRPM))
            {
                return false;
            }
            return true;
        }

        /// <summary>
        /// 读取真空度值
        /// 此处可实现欧美标双工位用不同真空度表，还未实现
        /// </summary>
        /// <returns></returns>
        private bool ReadVacuum()
        {
            
            try
            {               
                if (!GlobalPara.PresureDev.ReadValue(GlobalPara.spCONST218, ref m_VacuumVal)) return false;
            }
            catch (Exception ex)
            {
                MessageBox.Show("读取真空度失败:" + ex.ToString());
                return false;
            }
            return true;
        }
        
        
        
        #region 气缸电源控制
        /*
        /// <summary>
        /// 开关吸尘器电源
        /// </summary>
        /// <param name="bOn"></param>
        /// <returns></returns>
        private bool R4I4D_PowerOnOffCleaner(bool bOn)
        {
            if(bOn)
            {
                if(m_IsDC)
                {                   
                    HHC_R414D.WriteSingleY(spR4I4D,1, 4, 1);  //直流接在控制卡输出4上
                    Thread.Sleep(500); //等待500毫秒，电压升下来之后再读
                    ZW3414D.ReadElecPara(spZW3414D, ref GlobalPara.g_tpZW3414DVals);
                    if(GlobalPara.g_tpZW3414DVals.Volt<1)
                    {
                       DialogResult dr= MessageBox.Show(this,"电源上电失败，请检查交直流档位是否在直流位置，\r\n确认档位正确后，请单击“OK”继续测试，否则单击“Cancel”停止测试。","上电失败提示",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2);
                       if(dr==DialogResult.OK)
                       {
                           ZW3414D.ReadElecPara(spZW3414D, ref GlobalPara.g_tpZW3414DVals);
                           if (GlobalPara.g_tpZW3414DVals.Volt < 1)
                           {
                               MessageBox.Show("电源上电失败，测试停止，请确认电源无误后，再重新测试");
                               return false;
                           }
                           else
                           {
                               return true;
                           }
                          
                       }
                        else
                       {
                           return false;
                       }
                    }

                }
                else
                {                   
                    HHC_R414D.WriteSingleY(spR4I4D,1, 3, 1);  //交流接在控制卡输出3上
                    Thread.Sleep(500); //等待500毫秒，电压升下来之后再读
                    ZW3414D.ReadElecPara(spZW3414D, ref GlobalPara.g_tpZW3414DVals);
                    if (GlobalPara.g_tpZW3414DVals.Volt < 1)
                    {
                        DialogResult dr = MessageBox.Show(this, "电源上电失败，请检查交直流档位是否在直流位置，\r\n确认档位正确后，请单击“OK”继续测试，否则单击“Cancel”停止测试。", "上电失败提示", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                        if (dr == DialogResult.OK)
                        {
                            ZW3414D.ReadElecPara(spZW3414D, ref GlobalPara.g_tpZW3414DVals);
                            if (GlobalPara.g_tpZW3414DVals.Volt < 1)
                            {
                                MessageBox.Show("电源上电失败，测试停止，请确认电源无误后，再重新测试");
                                return false;
                            }
                            else
                            {
                                return true;
                            }
                            
                        }
                        else
                        {
                            return false;
                        }
                    }
                }
            }
            else
            {
                if (m_IsDC)
                {
                    HHC_R414D.WriteSingleY(spR4I4D,1, 4, 0);  //直流接在控制卡输出4上
                }
                else
                {
                    HHC_R414D.WriteSingleY(spR4I4D,1, 3, 0);  //交流接在控制卡输出3上
                }
            }

            return true;
        }

        /// <summary>
        /// 切换A、B箱子，切换欧美标准即切换欧美标对应的传感器，气路，电源
        /// </summary>
        /// <returns></returns>
        public bool R4I4D_SetBox()
        {
            if(GlobalPara.g_tpRecHead.BoxID=="A")
            {
                if(!HHC_R414D.WriteSingleY(spR4I4D, 2, 1, 0))  //默认A箱，此处关闭，等待转换到B箱时，再打开
                {
                    MessageBox.Show("A、B箱切换失败，请重新开始测试");
                }
            }
            else
            {
                if (!HHC_R414D.WriteSingleY(spR4I4D, 2, 1, 1))
                {
                    MessageBox.Show("A、B箱切换失败，请重新开始测试");
                }
            }
            Thread.Sleep(50); //切换延时， For switch delay
            return true;
        }
       */

        #endregion

        private bool SmartStart()
        {

            ReadDatas(); 
            if(Math.Abs(GlobalPara.g_tpZW3414DVals.Volt-GlobalPara.g_tpProgram.VoltSpec)>= GlobalPara.VolDiffer)
            {
                //实际电压和设定电压相差大于等于5V，是否继续测试?   The actual voltage and rated voltage is greater than 5V,\r\n Whether to continue testing?
                DialogResult dr = MessageBox.Show(null, $"实际电压和设定电压相差大于等于{GlobalPara.VolDiffer}V，是否继续测试?", "Err Tip:", MessageBoxButtons.YesNo);
                if (dr!=DialogResult.Yes)
                {
                    return false;
                }
            }

            InitStartValues();  //初始化相关变量
            SetStatusMsg("读取大气数据...", GlobalPara.COLOR_WORK);
            if (!ReadCTM(1))
            {  //读取温湿度及大气压错误，是否采用缺省值?   Read the temperature, humidity and atmospheric pressure error, \r\n and do you use the default value?
                if (MessageBox.Show(null, "读取温湿度及大气压错误，是否采用缺省值?", "Err Tip:", MessageBoxButtons.YesNo) == DialogResult.Yes)
                {
                    SetStatusMsg("读取温湿度大气压错误，请重试", GlobalPara.COLOR_FAIL);  //读取温湿度大气压错误，请重试   Read the temperature and humidity error, please try again
                    return false;
                }
            }
            for (int nIndex = 2; nIndex <= 16;nIndex++ )
            {
                GlobalPara.g_tpRecDetail[nIndex].RoomTemp = GlobalPara.g_tpRecDetail[1].RoomTemp;
                GlobalPara.g_tpRecDetail[nIndex].RoomHumi = GlobalPara.g_tpRecDetail[1].RoomHumi;
                GlobalPara.g_tpRecDetail[nIndex].RoomPress = GlobalPara.g_tpRecDetail[1].RoomPress;
            }

            if(GlobalPara.g_tpControlInfo.nCurStep==STEP_PRESET)
            {
                this.txtTestNum.Text = DateTime.Now.ToString("yyyyMMddHHmmss");
                GlobalPara.g_tpRecHead.RecID = this.txtTestNum.Text;
                if (!InsertHead()) return false;
                //if (!R4I4D_SetBox()) return false;
                SetStatusMsg("转盘复位中...", GlobalPara.COLOR_WORK);
                if (!HomeMoveBegin())
                {
                    GlobalPara.g_tpControlInfo.nCurStep = STEP_FAIL;
                    SetStatusMsg("原点复位失败", GlobalPara.COLOR_FAIL);
                    GlobalPara.SaveFailLog("原点复位失败");
                    return false;
                }
                else
                {
                    GlobalPara.g_tpControlInfo.nCurHole = 1;
                    GlobalPara.g_tpControlInfo.nCurStep = STEP_WARMUP;
                }
            }
            else
            {
                SetStatusMsg("测试之前请重新启动程序", GlobalPara.COLOR_FAIL);  //Please pause or Reset the program before Execution
                return false;
            }
            
            //启动Timer事件
            TimerTest.Enabled = true;
            SetStatusMsg("测试进行中...", GlobalPara.COLOR_WORK);  //Program is running...
            
            btnStart.Enabled = false;
            return true;
        }

        /// <summary>
        /// 发送状态信息到Status label
        /// </summary>
        /// <param name="strMsg">信息内容字符串</param>
        /// <param name="nColor">颜色</param>
        private void SetStatusMsg(string strMsg,Color color)
        {
            this.lblStatus.Text = strMsg;
            this.lblStatus.BackColor = color;
        }

        /// <summary>
        /// 初始化起始变量
        /// </summary>
        private void InitStartValues()
        {
            m_bTimerDeny = false;
            GlobalPara.g_tpControlInfo.nCurStep = STEP_PRESET;
            GlobalPara.g_tpControlInfo.nCurHole = 1;
            GlobalPara.g_tpControlInfo.WarmUpTime = 0;
            GlobalPara.g_tpControlInfo.ReadCount = 0;
            GlobalPara.g_tpControlInfo.StableDelay = 0;
            GlobalPara.g_tpControlInfo.SwitchDelay = 0;

            SetHolesSelectToControl();

            m_intRPM = 0;  //电机转速           

        }

       

        #region 界面孔径选择与取消
        /// <summary>
        /// 将选好的孔径和孔径测试控制关联
        /// </summary>
        private void SetHolesSelectToControl()
        {
            for(int i=0;i<10;i++)
            {
                if (_listcbox[i].Checked)
                {
                    GlobalPara.g_tpHole[i+1].IsEnable = true;
                }
                else
                {
                    GlobalPara.g_tpHole[i+1].IsEnable = false;
                }
            }
        }
      

        private void cbAll_CheckedChanged(object sender, EventArgs e)
        {
           
            if (cbAll.Checked==true )
            {
                if (cbNone.Checked == true)
                {
                    cbNone.Checked = false;
                }
                SellectAllDiameters(_listcbox);
            }
        }

        private void cbNone_CheckedChanged(object sender, EventArgs e)
        {
           
            if (cbNone.Checked == true)
            {
                if (cbAll.Checked == true)
                {
                    cbAll.Checked = false;
                }
                UnSellectAllDiameters(_listcbox);
            }
        }


        /// <summary>
        /// 将所有孔径加入一个List
        /// </summary>
        private void addCheckboxToList()
        {
            _listcbox.Clear();
            _listcbox.Add(cb50);
            _listcbox.Add(cb40);
            _listcbox.Add(cb30);
            _listcbox.Add(cb23);
            _listcbox.Add(cb19);
            _listcbox.Add(cb16);
            _listcbox.Add(cb13);
            _listcbox.Add(cb10);
            _listcbox.Add(cb6_5);
            _listcbox.Add(cb0);
            _listcbox.Add(checkBox1);
            _listcbox.Add(checkBox2);
            _listcbox.Add(checkBox3);
            _listcbox.Add(checkBox4);
            _listcbox.Add(checkBox5);
            _listcbox.Add(checkBox6);
            for(int i=0;i<_listcbox.Count;i++)
            {
                _listcbox[i].Visible = false;
            }
        }
        /// <summary>
        /// 全选所有孔径
        /// </summary>
        /// <param name="listCb"></param>
        private void SellectAllDiameters(List<CheckBox> listCb)
        {
            for(int i=0;i<GlobalPara.g_tpHole.Length-1;i++)
            {
                listCb[i].Checked = true;
            }
        }
        /// <summary>
        /// 取消全选所有孔径
        /// </summary>
        /// <param name="listCb"></param>
        private void UnSellectAllDiameters(List<CheckBox> listCb)
        {
            for (int i = 0; i <= listCb.Count - 1; i++)
            {
                listCb[i].Checked = false;
            }
        }

        #endregion
      
        private void frmTest_FormClosing(object sender, FormClosingEventArgs e)
        {
            SaveRecInfo();
            //1.复位气缸位置

            //2.关闭电源
            //关闭AC电源
            MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.ACIONum, 1);
            //关闭DC供电
            MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.DCIONum, 1);
            //3.关闭串口
            if (GlobalPara.spBDSWL.IsOpen) GlobalPara.spBDSWL.Close();
            if (GlobalPara.spCONST218.IsOpen) GlobalPara.spCONST218.Close();
            if (GlobalPara.spQZ871.IsOpen) GlobalPara.spQZ871.Close();
            if (GlobalPara.spSDD4040.IsOpen) GlobalPara.spSDD4040.Close();
        }
        /// <summary>
        /// 获取界面设置信息
        /// </summary>
        /// <returns></returns>
        private bool GetRecInfo()
        {
            string strPath = System.AppDomain.CurrentDomain.SetupInformation.ApplicationBase + "ConditionSet.ini";
            IniIO iniOp = new IniIO(strPath);
            string strSection = "CONDITION";
            //GlobalPara.g_tpProgram.ReadCount = 3;                          //celia   2019-03-25   3次改为5次去掉最大值和最小值
            GlobalPara.g_tpProgram.ReadCount = 5;
            this.txtTestTime.Text = iniOp.IniReadValue(strSection, "TESTTIME");
            this.txtTestTime0.Text = iniOp.IniReadValue(strSection, "TESTTIME0");
            this.txtOpenOriTime.Text = iniOp.IniReadValue(strSection, "OPENORIFICETIME");
            this.txtWarmUpTime.Text = iniOp.IniReadValue(strSection, "WARMUPTIME");
            this.txtRateVol.Text = iniOp.IniReadValue(strSection, "RATEVOLTAGE");
            this.txtMotorModel.Text = iniOp.IniReadValue(strSection, "MODELNAME");
            this.txtRemark.Text = iniOp.IniReadValue(strSection, "REMARK");
            this.txtProductName.Text = iniOp.IniReadValue(strSection, "SERIALNO");
            this.txtProductModel.Text = iniOp.IniReadValue(strSection, "SAMPLENO");
            GlobalPara.VolDiffer = int.Parse(iniOp.IniReadValue("VolDiffer", "VALUE"));

            GlobalPara.g_tpProgram.TestTime = int.Parse(this.txtTestTime.Text);
            GlobalPara.g_tpProgram.TestTime0 = int.Parse(this.txtTestTime0.Text);
            GlobalPara.g_tpProgram.OpenOriTime = int.Parse(this.txtOpenOriTime.Text);
            GlobalPara.g_tpProgram.WarmUpTime = int.Parse(this.txtWarmUpTime.Text);
            GlobalPara.g_tpProgram.VoltSpec = double.Parse(this.txtRateVol.Text);
            int iRpm = int.Parse(iniOp.IniReadValue("RPM", "VALUE"));
            GlobalPara.g_tpProgram.IsUseRpm = iRpm==0?false:true;
            int usrmaxrecord = int.Parse(iniOp.IniReadValue("UseMaxRecord", "VALUE"));
            GlobalPara.g_tpProgram.UseMaxRecord = usrmaxrecord == 0 ? false : true;

            int num = GlobalPara.g_tpHole.Length;
            for(int i=1;i<=num;i++)
            {
                GlobalPara.g_tpRecDetail[i].RateVoltage = GlobalPara.g_tpProgram.VoltSpec;
            }
            GlobalPara.g_tpRecHead.MotorModel = this.txtMotorModel.Text;
            GlobalPara.g_tpRecHead.Remark = this.txtRemark.Text;
            GlobalPara.g_tpRecHead.ProductName = this.txtProductName.Text;
            GlobalPara.g_tpRecHead.ProductModel = this.txtProductModel.Text;
            if (GlobalPara.g_tpRecHead.BoxID == "B")  //只有欧标时才可以切换流量单位20260602
            {
                string strUnit = iniOp.IniReadValue(strSection, "UNIT");
                if (strUnit.Equals("0"))
                {
                    radioUnitLS.Checked = true;
                    GlobalPara.g_tpProgram.isUnitL = true;
                    GlobalPara.g_tpProgram.singleUnit = 1.0f;
                    this.dataGridView1.Columns[5].HeaderText = "流量Airflow\r\n(Q,L/s)";  //流量列名称改变
                }
                else
                {
                    radioUnitm3min.Checked = true;
                    GlobalPara.g_tpProgram.isUnitL = false;
                    GlobalPara.g_tpProgram.singleUnit = 0.06f;
                    this.dataGridView1.Columns[5].HeaderText = "流量Airflow\r\n(Q,m³/min)";  //流量列名称改变
                }
            }
            else
            {
                GlobalPara.g_tpProgram.singleUnit = 1.0f;
                panel3.Enabled = false;
            }
                //20250813取消交直流记忆

                //string strISDC = iniOp.IniReadValue(strSection, "ISDC");
                //if (strISDC.Equals("1"))
                //{
                //    radioDC.Checked = true;
                //}
                //else
                //{
                //    radioAC.Checked = true;
                //}

                GlobalPara.g_tpControlInfo.TestH = new double[num];
            GlobalPara.g_tpControlInfo.TestP1 = new double[num];
            GlobalPara.g_tpControlInfo.lngRPM = new long[num];
            return true;
        }

        /// <summary>
        /// 禁用、启用界面控件
        /// </summary>
        /// <param name="iOnOff">0-禁用控件，1-启用控件</param>
        private void ForbidInterfaceControl(int iOnOff)
        {
            if(iOnOff==0)
            {
                for (int i = 0; i < GlobalPara.g_tpHole.Length-1; i++)
                {
                    _listcbox[i].Enabled = false;
                }
                this.cbAll.Enabled = false;
                this.cbNone.Enabled = false;
                this.chkAC.Enabled = false;
                this.chkDC.Enabled = false;
                panel3.Enabled = false;
                this.btnStart.Enabled = false;
                //timerElec.Enabled = false;
                this.btnStop.Enabled = true;                
            }
            else
            {
                for (int i = 0; i < GlobalPara.g_tpHole.Length-1; i++)
                {
                    _listcbox[i].Enabled = true;
                }
                this.cbAll.Enabled = true;
                this.cbNone.Enabled = true;
                this.chkAC.Enabled = true;
                this.chkDC.Enabled = true;
                if (GlobalPara.g_tpRecHead.BoxID == "B")
                {
                    panel3.Enabled = true;
                }                    
                this.btnStart.Enabled = true;
                //timerElec.Enabled = true;
                this.btnStop.Enabled = false;
            }
            
        }

        /// <summary>
        /// 保存界面设置信息
        /// </summary>
        /// <returns></returns>
        private bool SaveRecInfo()
        {            
           // GlobalPara.g_tpProgram.ReadCount = 3;
            GlobalPara.g_tpProgram.TestTime = int.Parse(this.txtTestTime.Text);
            GlobalPara.g_tpProgram.TestTime0 = int.Parse(this.txtTestTime0.Text);
            GlobalPara.g_tpProgram.OpenOriTime = int.Parse(this.txtOpenOriTime.Text);
            GlobalPara.g_tpProgram.WarmUpTime = int.Parse(this.txtWarmUpTime.Text);
            GlobalPara.g_tpProgram.VoltSpec = double.Parse(this.txtRateVol.Text);
            GlobalPara.g_tpRecHead.MotorModel = this.txtMotorModel.Text ;           
            GlobalPara.g_tpRecHead.Remark = this.txtRemark.Text; 
            GlobalPara.g_tpRecHead.ProductName = this.txtProductName.Text;
            GlobalPara.g_tpRecHead.ProductModel = this.txtProductModel.Text;
            double douVoltSpec = double.Parse(this.txtRateVol.Text);
            for (int i = 1; i <= 16; i++)
            {
                GlobalPara.g_tpRecDetail[i].RateVoltage = douVoltSpec;
            }

            /*
             *MODELNAME=型号1
                SERIALNO=1234
                SAMPLENO=1234
                RATEVOLTAGE=220
                TESTTIME=10
                WARMUPTIME=180
                OPENORIFICETIME=10
                UNIT=0
                REMARK=备注
             */
            string strPath = System.AppDomain.CurrentDomain.SetupInformation.ApplicationBase + "ConditionSet.ini";
            IniIO iniOp = new IniIO(strPath);
            iniOp.IniWriteValue("CONDITION", "MODELNAME", GlobalPara.g_tpRecHead.MotorModel);
            iniOp.IniWriteValue("CONDITION", "SERIALNO", GlobalPara.g_tpRecHead.ProductName);
            iniOp.IniWriteValue("CONDITION", "SAMPLENO", GlobalPara.g_tpRecHead.ProductModel);
            iniOp.IniWriteValue("CONDITION", "RATEVOLTAGE", GlobalPara.g_tpProgram.VoltSpec.ToString());
            iniOp.IniWriteValue("CONDITION", "TESTTIME", GlobalPara.g_tpProgram.TestTime.ToString());
            iniOp.IniWriteValue("CONDITION", "TESTTIME0", GlobalPara.g_tpProgram.TestTime0.ToString());
            iniOp.IniWriteValue("CONDITION", "WARMUPTIME", GlobalPara.g_tpProgram.WarmUpTime.ToString());
            iniOp.IniWriteValue("CONDITION", "OPENORIFICETIME", GlobalPara.g_tpProgram.OpenOriTime.ToString());
            iniOp.IniWriteValue("CONDITION", "REMARK", GlobalPara.g_tpRecHead.Remark);
            if( GlobalPara.g_tpProgram.isUnitL)
            {
                iniOp.IniWriteValue("CONDITION", "UNIT", "0");
            }
            else
            {
                iniOp.IniWriteValue("CONDITION", "UNIT", "1");
            }
            if(m_IsDC)
            {
                iniOp.IniWriteValue("CONDITION", "ISDC", "1");
            }
            else
            {
                iniOp.IniWriteValue("CONDITION", "ISDC", "0");
            }

            return true;
        }
        private void btnStart_Click(object sender, EventArgs e)
        {
            if (!m_TestModeManual) //自动模式才检测交直流
            {
                if (!chkAC.Checked && !chkDC.Checked)
                {
                    MessageBox.Show("请先选择交直流");
                    return;
                }
            }
            ForbidInterfaceControl(0);
            SaveRecInfo(); //保存界面设置信息

            if(!m_TestModeManual)  //自动模式才进行自动上电
            {
                if (!YK_PowerOnOffCleaner(true))
                {
                    ForbidInterfaceControl(1);
                    YK_PowerOnOffCleaner(false);
                    btnStart.Enabled = true;
                    btnStop.Enabled = false;
                    GlobalPara.g_tpControlInfo.nCurStep = STEP_FAIL;
                    SetStatusMsg("启动测试失败，请重试", GlobalPara.COLOR_FAIL);
                    return;
                }
            }
            
            Thread.Sleep(1000);
            m_bForceExit = false;
            this.dataGridView1.Rows.Clear();
            SetStatusMsg("测试启动...", GlobalPara.COLOR_WORK);
            timerElec.Enabled = false;
            if (!SmartStart())
            {                    
                StopTest(STOPMODE_FAIL);
                return;
            }
        }

        private void btnStop_Click(object sender, EventArgs e)
        {
            StopTest(STOPMODE_MANUAL);
           
        }
        /// <summary>
        /// 结束测试
        /// </summary>
        /// <param name="iStopMode">结束测试模式
        /// 0-正常测试结束，1-手动测试结束，2-测试失败结束/param>
        private void StopTest(int iStopMode)
        {
            m_bForceExit = true;           
            YK_PowerOnOffCleaner(false);
            TimerTest.Enabled = false;
            switch(iStopMode)
            {
                case STOPMODE_NORMAL:
                    SetStatusMsg("测试结束，OK", GlobalPara.COLOR_PASS);
                    break;
                case STOPMODE_MANUAL:
                    SetStatusMsg("手动结束测试", GlobalPara.COLOR_FAIL);
                    break;
                case STOPMODE_FAIL:
                    SetStatusMsg("测试结束，FAIL", GlobalPara.COLOR_FAIL);
                    break;
            }
            ForbidInterfaceControl(1);
            _IsFirstReadManualElec = true;
            timerElec.Enabled = true;
        }

        private void btnExport_Click(object sender, EventArgs e)
        {
            timerElec.Enabled = false;
            frmQuery fq = new frmQuery(ref_db);
            DialogResult dr= fq.ShowDialog();
            fq.Dispose();
            timerElec.Enabled = true;
        }


        private void radioUnitLS_CheckedChanged(object sender, EventArgs e)
        {
            if(radioUnitLS.Checked)
            {
                GlobalPara.g_tpProgram.isUnitL = true;
                GlobalPara.g_tpProgram.singleUnit = 1.0f;
                this.dataGridView1.Columns[5].HeaderText = "流量Airflow\r\n(Q,L/s)";  //流量列名称改变
            }
        }

        private void radioUnitm3min_CheckedChanged(object sender, EventArgs e)
        {
            if (radioUnitm3min.Checked)
            {
                
                GlobalPara.g_tpProgram.isUnitL = false;
                GlobalPara.g_tpProgram.singleUnit = 0.06f;
                this.dataGridView1.Columns[5].HeaderText = "流量Airflow\r\n(Q,m³/min)";  //流量列名称改变
            }
        }       

        private void frmTest_MouseClick(object sender, MouseEventArgs e)
        {
            if(e.Button==MouseButtons.Right)
            {              
                cmMenuRight.Show(e.X, e.Y);
            }
        }

        private void 调试ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            timerElec.Stop();
            
            if (GlobalPara.g_tpProgram.IsUseRpm)
            {
                bgwRPM.CancelAsync();
            }
            GlobalPara.g_tpProgram.VoltSpec = double.Parse(this.txtRateVol.Text);
            frmDebug fd = new frmDebug();
            fd.ShowDialog();
            fd.Dispose();
            Thread.Sleep(500);
            timerElec.Start();
            if(GlobalPara.g_tpProgram.IsUseRpm)
            {
                bgwRPM.RunWorkerAsync();
            }
        }

        private void 关于ToolStripMenuItem_Click(object sender, EventArgs e)
        {

            MessageBox.Show("             吸尘器性能测试系统\r\n                 版本号：V2.0.0", "关于", MessageBoxButtons.OK);
            //MessageBox.Show("              空气特性测试系统\r\n   布拉捷精密科技(苏州)有限公司\r\n              版本号：V1.1.0", "关于", MessageBoxButtons.OK);
        }


        /*
          if (radioDC.Checked)
            {
                m_IsDC = true;
                //关闭AC电源
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.ACIONum, 1);
                //打开DC供电
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.DCIONum, 0);
            }
         if (radioAC.Checked)
            {
                m_IsDC = false;
                //关闭DC供电
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.DCIONum, 1);
                //打开AC电源
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.ACIONum, 0);
            }
         */
        /// <summary>
        /// 切换交直流
        /// </summary>
        private void chkAC_CheckedChanged(object sender, EventArgs e)
        {
            if (chkAC.Checked)
            {
                chkDC.Checked = false;
                m_IsDC = false;

                //关闭DC供电
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.DCIONum, 1);
                //打开AC电源
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.ACIONum, 0);
            }
            else
            {
                //关闭AC电源
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.ACIONum, 1);
            }
        }
        /// <summary>
        /// 切换交直流
        /// </summary>
        private void chkDC_CheckedChanged(object sender, EventArgs e)
        {
            if (chkDC.Checked)
            {
                chkAC.Checked = false;
                m_IsDC = true;
                if (GlobalPara.g_PowerSet.UseDCPower == 1)
                {
                    GlobalPara.g_tpProgram.VoltSpec = double.Parse(txtRateVol.Text.Trim());
                    if (!GlobalPara.DCPower.SetTargetVol(GlobalPara.spDCPower, GlobalPara.g_PowerSet.DCVDecimalPlaces, (float)GlobalPara.g_tpProgram.VoltSpec + GlobalPara.g_PowerSet.DCVCompensation))
                    {
                        SetStatusMsg("设定直流电源电压失败", Color.Red);                       
                    }
                    Thread.Sleep(50);
                    if (!GlobalPara.DCPower.PowerOutPut(GlobalPara.spDCPower, true))
                    {
                        SetStatusMsg("直流电源上电失败", Color.Red);                       
                    }
                }
                //关闭AC电源
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.ACIONum, 1);
                //打开DC供电
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.DCIONum, 0);
            }
            else
            {
                if (GlobalPara.g_PowerSet.UseDCPower == 1)
                {                   
                    if (!GlobalPara.DCPower.PowerOutPut(GlobalPara.spDCPower, true))
                    {
                        SetStatusMsg("直流电源上电失败", Color.Red);
                    }
                }
                //关闭DC供电
                MCC1410.YK_out_bit(GlobalPara.g_MCC1410Para.DCIONum, 1);
            }
        }
       
        

        private void frmTest_FormClosed(object sender, FormClosedEventArgs e)
        {
            System.Diagnostics.Process.GetCurrentProcess().Kill();  //终止所有进程
        }
        /// <summary>
        /// 电参数采集，以及真空度采集
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void timerElec_Tick(object sender, EventArgs e)
        {
            if (Interlocked.Exchange(ref iTimerElecLock, 1) == 0)  //防止重入
            {
                //ReadCTM(1);
                //Console.WriteLine("Go To TimerElec:iTimerElecLock=1");
                if (!m_TestModeManual)
                {
                    GlobalPara.ElectricDev.ReadElecPara(GlobalPara.spQZ871, ref GlobalPara.g_tpZW3414DVals);
                    this.txtVoltage.Text = Math.Round(GlobalPara.g_tpZW3414DVals.Volt, 1).ToString();
                    if(!m_IsDC)
                    {
                        this.txtFrequency.Text = Math.Round(GlobalPara.g_tpZW3414DVals.Freqency, 1).ToString();
                    }
                    else
                    {
                        this.txtFrequency.Text = "0";
                    }
                    this.txtCurrent.Text = Math.Round(GlobalPara.g_tpZW3414DVals.Current, 2).ToString();
                    //this.txtFrequency.Text = Math.Round(GlobalPara.g_tpZW3414DVals.Freqency, 1).ToString();
                    this.txtInPower.Text = Math.Round(GlobalPara.g_tpZW3414DVals.Power, 1).ToString();
                }
                Application.DoEvents();
                Interlocked.Exchange(ref iTimerElecLock, 0);
            }
        }
                
        /// <summary>
        /// timer读取转速
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void TimerRPM_Elapsed(object sender, System.Timers.ElapsedEventArgs e)
        {
            if (Interlocked.Exchange(ref iTimerRPMLock, 1) == 0)
            {
                UInt16 tmpUint = 0;
                
                if (!ReadRPM(ref tmpUint))
                {
                    MessageBox.Show("读取转速失败");
                }
                else
                {
                    m_intRPM = (UInt16)(tmpUint * 60);  //此处每秒的值待验证，需要和debug窗体中测试出来的值做比较
                    this.Invoke(new MethodInvoker(delegate ()
                    {
                        txtRPM.Text = m_intRPM.ToString();

                    }));
                }

                Interlocked.Exchange(ref iTimerRPMLock, 0);
            }
        }

        /// <summary>
        /// backgrounder 读取转速
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void bgwReadRPM_Work(object sender,DoWorkEventArgs e)
        {
            UInt16 tmpRPM = 0;
            while (true)
            {
                A2_SDD4040_AD1.RPMStartTime = Environment.TickCount;
                //Thread.Sleep(3000);
                GlobalPara.Delay(2000);
                if (!ReadRPM(ref tmpRPM))
                {
                   // MessageBox.Show("读取转速失败");
                    GlobalPara.SaveFailLog("读取转速失败");
                }
                else
                {
                    int iTime=(A2_SDD4040_AD1.RPMEndTime-A2_SDD4040_AD1.RPMStartTime);
                    m_intRPM = (UInt16)(1000*tmpRPM * 60/ iTime);  //此处每秒的值待验证，需要和debug窗体中测试出来的值做比较
                    this.Invoke(new MethodInvoker(delegate ()
                    {
                        txtRPM.Text = m_intRPM.ToString();

                    }));

                }
                if(bgwRPM.CancellationPending)
                {
                    e.Cancel = true;
                   // MessageBox.Show("读取转速进程取消");
                    break;
                }


            }
        }

        private void bgwRPM_WorkerCompleted(object sender,RunWorkerCompletedEventArgs e)
        {
            if(e.Error !=null)
            {
                MessageBox.Show("读取转速后台进程出错");
            }
        }

        private void frmTest_Activated(object sender, EventArgs e)
        {
            timerElec.Start();
            //TimerRPM.Start();
            //bgwRPM.RunWorkerAsync();
        }
                
        /// <summary>
        /// 手动测试
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void radioButtonManual_CheckedChanged(object sender, EventArgs e)
        {
            if(radioButtonManual.Checked)
            {
                m_TestModeManual = true;
                GlobalPara.g_tpProgram.ReadCount = 1;
            }
           
            
        }
        /// <summary>
        /// 自动测试
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void radioButtonAuto_CheckedChanged(object sender, EventArgs e)
        {
            if(radioButtonAuto.Checked)
            {
                m_TestModeManual = false;
                //GlobalPara.g_tpProgram.ReadCount = 3;    //celia   2019-03-25   3次改为5次去掉最大值和最小值
                GlobalPara.g_tpProgram.ReadCount = 5;
            }
            
        }


        #region 孔径选择
        private void CheckBox_CheckedChanged(object sender, EventArgs e)
        {
            CheckBox cb = sender as CheckBox;
            int num =Convert.ToInt32( cb.Tag);
            if (cb.Checked)
            {
                GlobalPara.g_tpHole[num].IsEnable = true;
            }
            else
            {
                GlobalPara.g_tpHole[num].IsEnable = false;
            }
        }
        #endregion

        private void dataGridView1_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {

        }

      
    }
}



/*
孔径尺寸：50,40,30,23,19,16,13,10,6.5,0
欧标



*/