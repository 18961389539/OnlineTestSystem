
using NPOI.SS.Formula.Functions;
using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AirPerformanceTestSystem.Device
{
    /// <summary>
    /// 负压单位
    /// </summary>
    public enum PressureUnit {
        kPa = 1133,
        Pa = 1130,
        MPa = 1132,
        bar = 1137,
        mbar = 1138,
        psi = 1141,
        kgf_cm2 = 1145,
        inH2O = 1147,
        mmH2O = 1150,
        inHg = 1156,
    }
    
    public class CONST218A : IPresureDev
    {

        /// <summary>
        /// 读取真空度值
        /// </summary>
        /// <param name="douH">读到的真空度值</param>
        /// <returns>读取真空度是否成功</returns>
        public bool ReadValue(SerialPort m_locCOM, ref Single douH)
        {
           
            lock (GlobalPara.lockobjectADAM4012)
            {
                bool result = false;
                try
                {
                    if (!m_locCOM.IsOpen)
                    {
                        m_locCOM.Open();
                    }
                    string strCmd = "PRESsure? 1";  // \r\n回车换行
                    m_locCOM.DiscardInBuffer();  //清空串口接收缓冲区                   
                    m_locCOM.WriteLine(strCmd);
                    string ret= m_locCOM.ReadLine();
                    if(ret.Length>=9)
                    {
                        string[] strval = ret.Split(',');
                        douH =Math.Abs( Convert.ToSingle(strval[0]));
                        CurUint = strval[1];
                        result = true;
                    }
                    else
                    {
                        GlobalPara.SaveFailLog("CONST218A_ReadValue串口通讯失败");
                        return false;
                    }                    
                }
                catch (Exception ex)
                {
                    GlobalPara.SaveFailLog("CONST218A_ReadValue串口通讯失败:" + ex.ToString());                   
                }

                return result;
            }
        }
        /// <summary>
        /// 切换真空度单位
        /// </summary>
        /// <param name="strUnit">对应单位简写代码</param>
        /// <returns>切换是否成功</returns>
        public bool SwitchUnit(SerialPort m_locCOM, string strUnit)
        {            
            bool result = false;
            int intRetryCount = 0;
            int iReRead = 0;
            try
            {
                string unit = "";
                if (strUnit.ToUpper() == "INH2O")
                {
                    unit = "1147";
                }
                else if (strUnit.ToUpper() == "KPA")
                {
                    unit = "1133";
                }
                string strCmd = "PRESsure:UNIT " + unit + "\r\n";  // \r\n回车换行
                if (!m_locCOM.IsOpen)
                {
                    m_locCOM.Open();
                }
            Retry:

                m_locCOM.DiscardInBuffer();  //清空串口接收缓冲区
                m_locCOM.Write(strCmd);
                do
                {
                    //Application.DoEvents();
                    Thread.Sleep(10);
                    intRetryCount += 1;
                    if (intRetryCount > 50)
                    {
                        iReRead += 1;
                        if (iReRead > 3)
                        {                            
                            GlobalPara.SaveFailLog("CONST218A_SwitchUnit串口通讯失败");
                            return false;
                        }
                        intRetryCount = 0;
                        goto Retry;
                    }

                }
                while (m_locCOM.BytesToRead < 2);
                result = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Const218A-SwitchUnit:" + ex.ToString());
            }

            return result;
        }
        public static string GetUnitName(PressureUnit unit)
        {

            switch (unit)
            {
                case PressureUnit.kPa:
                    return "kPa";
                case PressureUnit.Pa:
                    return "Pa";
                case PressureUnit.MPa:
                    return "MPa";
                case PressureUnit.bar:
                    return "bar";
                case PressureUnit.mbar:
                    return "mbar";
                case PressureUnit.psi:
                    return "psi";
                case PressureUnit.kgf_cm2:
                    return "kgf/cm2";
                case PressureUnit.inH2O:
                    return "inH2O";
                case PressureUnit.mmH2O:
                    return "mmH2O";
                case PressureUnit.inHg:
                    return "inHg";
                default:
                    return "kPa";
            }
        }

        public bool Zero(SerialPort m_locCOM)
        {
            lock (GlobalPara.lockobjectADAM4012)
            {
                bool result = false;
                try
                {
                    if (!m_locCOM.IsOpen)
                    {
                        m_locCOM.Open();
                    }
                    string strCmd = "PRESsure:ZERO";  // \r\n回车换行
                    m_locCOM.DiscardInBuffer();  //清空串口接收缓冲区                   
                    m_locCOM.WriteLine(strCmd);                    
                }
                catch (Exception ex)
                {
                    GlobalPara.SaveFailLog("CONST218A_Zero串口通讯失败:" + ex.ToString());
                }

                return result;
            }
        }

        public string CurUint { get;  set; }
    }
}
