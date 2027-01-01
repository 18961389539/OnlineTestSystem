using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AirPerformanceTestSystem
{
    public struct tpProgram
    {
        public int ProgID;
        public string ProgName;
        public string Model;
        public double VoltSpec;  //额定电压
        public double PowerSpec;  //额定功率
        public double FreqSpec;  //额定频率
        public int WarmUpTime;  //热机时间
        public int TestTime;  //读值前的测试持续（稳定）时间
        public int TestTime0;  //0孔读值前的测试持续（稳定）时间
        public int ReadCount;  //每个孔读几次值
        public int OpenOriTime;  //孔位切换时间
        public string Remark;   //备注
        /// <summary>
        /// 单位是否是L/S
        /// </summary>
        public bool isUnitL;  //单位是否是L/s
        /// <summary>
        /// 单位换算
        /// </summary>
        public Single singleUnit; //流量单位，L/S时，=1.0，m³/min=0.06

        public bool IsUseRpm;
        /// <summary>
        /// 求最大值时使用最大记录值
        /// </summary>
        public bool UseMaxRecord;
    }

    public struct tpRecHead
    {
        public string RecID; //N0.
        public int ProgID;
        public string ProgName;
        public string BoxID;
        public string Tester;
        public string Remark;
        public string TestObject;
        public string TestType;
        public string ProductName;
        public string ProductModel;
        public double MaxInputPower;
        public double NomInputPower;
        public double MaxP2;
        public double MaxP2Cal;
        public double MaxPress;
        public double MaxEta;
        public double MaxFlow;
        public double MaxFlowCal;
        public double RoomTemp;
        public double RoomPress;
        public double RoomHumi;
        public string TestPCName;

        public string MotorModel;
    }

   public struct tpRecDetail
    {
       public string RecID;
       public double HoleID;
       public double HoleSize;
       public double TestVolt;
       public double TestCurrent;
       public double TestPower;       

       public double TestFreq;
       public double TestQ;
       public double TestH;
       public double CorrectH;
       public double TestP2;

       public double TestEta;
       public double RoomTemp;
       public double RoomPress;
       public double RoomHumi;
       public double RoomTw;       

       public double RateVoltage;
       public double VoltageOffset;
       public double VrvVm;
       public double CorrectTestPower;

       public double P_RH;  //ΔPRH
       public double Dm;

       public long RPM;  //转速

    }
    public struct tpHole
    {
        /// <summary>
        /// 孔径尺寸
        /// </summary>
        public double HoleSize;
        /// <summary>
        /// 对应孔径真空度修正系数
        /// </summary>
        public double HoleHK;
        /// <summary>
        /// 对应孔径是否测试
        /// </summary>
        public bool IsEnable;
    }

    public struct tpControlInfo
    {
        public int nCurStep;
        public int nCurHole;
        public double WarmUpTime;
        public double StableDelay;
        public int ReadCount;
        public double SwitchDelay;
        public double[] TestH;
        public double[] TestP1;
        public long[] lngRPM;
    }

    public struct tpZW3414DVals
    {
       public Single Volt;
       public Single Current;
       public Single Power;
       public Single Freqency;
       public Single PRate;
       public Single fResistor;
    }
    public struct tpDWSPT5WVal
    {
        public Single Temperature;
        public Single Humidity;
        public Single Atmo_Pressure;
    }


    /// <summary>
    /// 差压变送器参数
    /// </summary>
    public struct DifferentialGauge
    {
        /// <summary>
        /// 差压变送器量程下限
        /// </summary>
        public float VacuLo { get; set; }
        /// <summary>
        /// 差压变送器量程上限
        /// </summary>
        public float VacuHi;
        /// <summary>
        /// 差压变送器输出模拟电流下限
        /// </summary>
        public float CurLo;
        /// <summary>
        /// 差压变送器输出模拟电流上限
        /// </summary>
        public float CurHi;
        /// <summary>
        /// 差压变送器真空度值修正值，直接加在读取值上
        /// </summary>
        public float Amend;
        /// <summary>
        /// 差压变送器0kPa时的真空度值
        /// </summary>
        public float Volt0V;
    }

    public class MCC1410Para
    {
        /// <summary>
        /// 轴编号
        /// </summary>
        public short AxisNum = 0;
        /// <summary>
        /// 压紧气缸IO输出编号
        /// </summary>
        public short YaJinIONum = 3;
        /// <summary>
        /// 泄压气缸IO输出编号
        /// </summary>
        public short XieYaIONum = 2;
        /// <summary>
        /// 交流供电IO
        /// </summary>
        public short ACIONum = 1;
        /// <summary>
        /// DC供电IO
        /// </summary>
        public short DCIONum = 1;
        /// <summary>
        /// A箱子压紧气缸后退到位
        /// </summary>
        public short HouTuiDaoWeiB = 1;
        /// <summary>
        /// B箱子压紧气缸后退到位
        /// </summary>
        public short HouTuiDaoWeiA= 2;
        /// <summary>
        /// 初始速度
        /// </summary>
        public int BeginSpeed = 5000; 
        /// <summary>
        /// 最大速度
        /// </summary>
        public int DrvSpeed = 20000;
        /// <summary>
        /// 加速时间
        /// </summary>
        public double AccTime = 1;
        /// <summary>
        /// 正方向为1，负方向为-1
        /// </summary>
        public int Dir = 1; //
        /// <summary>
        /// IEC孔位值
        /// </summary>
        public List<int> HolePosB=new List<int>();
        /// <summary>
        /// ASTM孔位值
        /// </summary>
        public List<int> HolePosA = new List<int>();
    }
   


}
