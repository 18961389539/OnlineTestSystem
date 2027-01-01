using AirPerformanceTestSystem.Device;
using MyDB;
using NPOI.SS.Formula.Functions;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;



namespace AirPerformanceTestSystem
{
   public static class GlobalPara
    {
       public static string strIniPath = System.AppDomain.CurrentDomain.SetupInformation.ApplicationBase + "ComPara.ini";
        public static string strYKParaPath = System.AppDomain.CurrentDomain.SetupInformation.ApplicationBase + "MCCPara.ini";
        public static string strHolsCfgPath = System.AppDomain.CurrentDomain.SetupInformation.ApplicationBase + "holes.cfg";
        public static string strPowerSetCfgPath = System.AppDomain.CurrentDomain.SetupInformation.ApplicationBase + "PowerSet.cfg";
        public static tpProgram g_tpProgram;
       public static tpRecHead g_tpRecHead;
       public static tpRecDetail[] g_tpRecDetail=new tpRecDetail[100];
       public static tpControlInfo g_tpControlInfo;
       public static string g_strSelectItem;
       public static tpHole[] g_tpHole=new tpHole[20];  //记录Hole的相关情况;
       public static tpZW3414DVals g_tpZW3414DVals=new tpZW3414DVals();  //电参数
       public static tpDWSPT5WVal g_tpDWSPT5WVal=new tpDWSPT5WVal();  //温湿度值
       public static MyDB.Database g_db = new Database();
       public static Single AmendB;  //欧标箱负压修正值
       public static Single AmendA;  //美标箱负压修正值
       public static double g_Dm;  //      

       public static Color COLOR_WORK = Color.SlateGray;
       public static Color COLOR_PASS = Color.Green;
       public static Color COLOR_FAIL = Color.Red;
       public static Color COLOR_ENABLE =Color.FromArgb(0x88FF88);
       public static Color COLOR_DISABLE =Color.FromArgb(0xCCCCCC);
       public static Color COLOR_NONE = Color.White;

        public static HolesCfg HolesCFG;

        /// <summary>
        /// 压力变送器配置参数
        /// </summary>
        public static DifferentialGauge g_DifferentialGauge;

       /// <summary>
       /// 负压表(风量仪)
       /// </summary>
       public static string AirFlowMeter { get; set; }
        /// <summary>
        /// 轴卡参数
        /// </summary>
        public static MCC1410Para g_MCC1410Para { get; set; }
        public static PowerSet g_PowerSet { get; set; }

        public static SerialPort spCONST218 = new SerialPort(); //负压表
        public static SerialPort spBDSWL = new SerialPort(); //大气压温湿度
        public static SerialPort spQZ871 = new SerialPort(); //电参表        
        public static SerialPort spSDD4040 =new SerialPort();//转速采集
        public static SerialPort spDCPower = new SerialPort();//转速采集

        /// <summary>
        /// 电参表设备
        /// </summary>
        public static IElectricDev ElectricDev=null;
        public static IPresureDev PresureDev = null;
        public static ITempHumiDev TempHumiDev = null;
        public static IRpmDev RPMDev = null;
        /// <summary>
        /// DC电源
        /// </summary>
        public static IPowerDev DCPower=null;

        /// <summary>
        /// 电压差范围
        /// </summary>
        public static int VolDiffer = 5;
        public static void InitCOM()
        {
            try
            {
                HolesCFG = CommonTool.JSONHelper.DeserializeJsonFileToObject<HolesCfg>(strHolsCfgPath);
                g_PowerSet = CommonTool.JSONHelper.DeserializeJsonFileToObject<PowerSet>(strPowerSetCfgPath);

                IniIO iniOp = new IniIO(GlobalPara.strIniPath);
                string para = "";

                string devtype= iniOp.IniReadValue("DeviceType", "TempHumi");                
                if(devtype.ToLower()!="none")  //温湿度  =none时未启用该硬件
                {           
                    para= iniOp.IniReadValue("COMPORT", devtype);
                    spBDSWL = InitSerialPort(para);
                    if (devtype == "BDSWL")
                    {
                        TempHumiDev = new BdswlTemHP();
                    }
                    else if (devtype == "DWSP")
                    {
                        TempHumiDev = new DWSPT5W();
                    }
                }
                devtype = iniOp.IniReadValue("DeviceType", "Presure");
                if (devtype.ToLower() != "none")  //负压表  =none时未启用该硬件
                {
                    para = iniOp.IniReadValue("COMPORT", devtype);
                    spCONST218 = InitSerialPort(para);
                    if (devtype == "CONST218")
                    {
                        PresureDev = new CONST218A();
                    }
                    else if (devtype == "CONST211")
                    {
                        PresureDev = new Const211();
                    }
                    else if (devtype == "ADAM")
                    {
                        PresureDev = new ADAM4012();
                    }
                    if (GlobalPara.g_tpRecHead.BoxID == "B")
                    {
                        PresureDev.SwitchUnit(spCONST218, "KPA");
                    }
                    PresureDev.Zero(spCONST218);
                }
                devtype = iniOp.IniReadValue("DeviceType", "Electric");
                if (devtype.ToLower() != "none")  //电参表  =none时未启用该硬件
                {
                    para = iniOp.IniReadValue("COMPORT", devtype);
                    spQZ871 = InitSerialPort(para);
                    if (devtype == "ZW3414D")
                    {
                        ElectricDev = new ZW3414D();
                    }
                    else if (devtype == "QZ871")
                    {
                        ElectricDev = new QZ871XC();
                    }                   
                }
                devtype = iniOp.IniReadValue("DeviceType", "RPM");
                if (devtype.ToLower() != "none")  //转速  =none时未启用该硬件
                {
                    para = iniOp.IniReadValue("COMPORT", devtype);
                    spSDD4040 = InitSerialPort(para);
                    if (devtype == "SDD4040")
                    {
                        RPMDev = new A2_SDD4040_AD1();
                    }                    
                }
                devtype = iniOp.IniReadValue("DeviceType", "DCPOWER");
                if (devtype.ToLower() != "none")  //转速  =none时未启用该硬件
                {
                    para = iniOp.IniReadValue("COMPORT", devtype);
                    spDCPower = InitSerialPort(para);
                    if (devtype == "MAINSDC")
                    {
                        DCPower = new MAINSDC();
                    }
                }

                /*
                //温湿度                
                spBDSWL.PortName = iniOp.IniReadValue("COMPORT", "BDSWL");
                spBDSWL.BaudRate = 9600;
                spBDSWL.Parity = Parity.None;
                spBDSWL.DataBits = 8;
                spBDSWL.StopBits = StopBits.One;
                spBDSWL.ReadTimeout = 3000;
                spBDSWL.WriteTimeout = 3000;
                //电参数              
                spQZ871.PortName = iniOp.IniReadValue("COMPORT", "QZ871");                
                spQZ871.BaudRate = 9600;
                spQZ871.Parity = Parity.None;
                spQZ871.DataBits = 8;
                spQZ871.StopBits = StopBits.One;
                spQZ871.ReadTimeout = 3000;
                spQZ871.WriteTimeout = 3000;
                //负压表              
                spCONST218.PortName = iniOp.IniReadValue("COMPORT", "CONST218");
                spCONST218.BaudRate = 9600;
                spCONST218.Parity = Parity.None;
                spCONST218.DataBits = 8;
                spCONST218.StopBits = StopBits.Two;
                spCONST218.RtsEnable = false;
                spCONST218.ReadTimeout = 3000;
                spCONST218.WriteTimeout = 3000;
                spCONST218.NewLine = "\r\n";
                //SwitchUnit(spCONST218,"kPa");

                //转速                
                spSDD4040.PortName = iniOp.IniReadValue("COMPORT", "SDD4040");
                spSDD4040.BaudRate = 19200;
                spSDD4040.Parity = Parity.None;
                spSDD4040.DataBits = 8;
                spSDD4040.StopBits = StopBits.One;
                spSDD4040.ReadTimeout = 3000;
                spSDD4040.WriteTimeout = 3000;
                */
            }
            catch (Exception ex){
                MessageBox.Show("串口参数初始化失败：\r\n"+ex.Message);
            }
        }

        public static bool SaveHolesCfg()
        {
            try
            {
                string cfg = CommonTool.JSONHelper.SerializeObject(HolesCFG);
                System.IO.File.WriteAllText(strHolsCfgPath, cfg);
                return true;
            }
            catch
            {

            }
            return false;
        }

        private static SerialPort InitSerialPort(string para)
        {
            SerialPort sp = new SerialPort();
            string[] para1 = para.Split(',');
            sp.PortName = para1[0];
            sp.BaudRate = int.Parse(para1[1]);
            sp.Parity = (Parity)(int.Parse(para1[2]));
            sp.DataBits = int.Parse(para1[3]);
            sp.StopBits = (StopBits)(int.Parse(para1[4]));
            return sp;
        }

        private static object locLogObj = new object();

        /// <summary>
        /// 保存错误信息
        /// </summary>
        /// <param name="str"></param>
        /// <returns></returns>
        public static bool SaveFailLog(string str)
       {
            lock (locLogObj)
            {

                string logPath = System.AppDomain.CurrentDomain.SetupInformation.ApplicationBase + "ErrLog.txt"; ;
                if (!File.Exists(logPath))
                {
                    File.Create(logPath);
                }
                try
                {
                    FileStream fs = new FileStream(logPath, FileMode.Append);
                    StreamWriter sw = new StreamWriter(fs);
                    sw.Write(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + str + "\r\n");
                    sw.Flush();  //清空缓冲区
                    sw.Close();
                    fs.Close();
                    return true;
                }
                catch (Exception ex)
                {
                   // MessageBox.Show("global.SaveFailLog:" + ex.ToString());
                    return false;
                }
            }           
       }

       public static void Delay(int milliSecond)
       {
           int start = Environment.TickCount;
           while(Math.Abs(Environment.TickCount-start)<milliSecond)
           {
                //  Application.DoEvents();
                Thread.Sleep(100);
           }
       }

       public static object lockobjectR4I4D = new object();
        public static object lockobjectADAM4012 = new object();
        public static object lockobjectSDD4040 = new object();
        public static object lockobjectDWSPT5W = new object();
        public static object lockobjectZWD3414D = new object();
        public static object lockobjectSGHARTToModbus = new object();
        public static object lockobjectDCPOWER = new object();
    }
}
