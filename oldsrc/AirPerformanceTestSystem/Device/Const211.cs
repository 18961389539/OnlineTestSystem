using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.IO.Ports;
using System.Windows.Forms;
using AirPerformanceTestSystem;
using System.Threading;
using Modbus.Utility;

namespace AirPerformanceTestSystem.Device
{
    public class Const211: IPresureDev
    {
        //private SerialPort m_locCOM;

        //真空度值显示单位简写
        private const string UNIT_KPA = "KPA" ;                                                  //kPa
        private const string UNIT_INH2O = "INH2O";                                               //inHg
        private const string UNIT_INHG = "INHG";                                                 //inHg
        private const string UNIT_HG = "HG";                                                     //mmHg
        private const string UNIT_H20 = "H2O" ;                                                  //mmH2O
        private const string UNIT_KGF = "KGF" ;                                                  //Kgf/cm2
        private const string UNIT_MPA = "MPA";                                                   //MPa

        //public Const211_Protocol(SerialPort spCom)
        //{
        //    m_locCOM = spCom;
        //    if (!m_locCOM.IsOpen) m_locCOM.Open();
        //}
        /// <summary>
        /// 读取真空度值
        /// </summary>
        /// <param name="douH">读到的真空度值</param>
        /// <returns>读取真空度是否成功</returns>
        public bool ReadValue(SerialPort m_locCOM,ref Single douH)
        {
            int intRetryCount = 0;
            int iReRead = 0;
            lock (GlobalPara.lockobjectADAM4012)
            {
                bool result = false;
                try
                {
                    if (!m_locCOM.IsOpen)
                    {
                        m_locCOM.Open();
                    }
                    //string strCmd = "255:R:MRMD+\r\n";  // \r\n回车换行,多了个加号
                    string strCmd = "001:R:MRMD\r\n";  // \r\n回车换行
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
                                // MessageBox.Show("DWSPT5W_ReadValue串口通讯失败");
                                GlobalPara.SaveFailLog("CONST211_ReadValue串口通讯失败");
                                return false;
                            }
                            intRetryCount = 0;
                            goto Retry;
                        }
                    }
                    while (m_locCOM.BytesToRead <= 23);
                    Thread.Sleep(1);
                    //'返回格式   001:F:MRMD:-000.001:KPA+回车  001:F:MRMD:-000.137:KPA
                    //string strBuf = m_locCOM.ReadLine();
                    string strBuf = m_locCOM.ReadTo("\0");
                    if (strBuf.Substring(4, 1) == "F")
                    {
                        string strValue = strBuf.Substring(11, 8);
                        //douH = Double.Parse(strValue);
                        douH = float.Parse(strValue);
                        douH = Math.Abs(douH );
                        result = true;
                    }
                    else
                    {
                        MessageBox.Show("Const211_Protocol-ReadValue:真空度读取返回错误");
                    }

                }
                catch (Exception ex)
                {
                    MessageBox.Show("Const211_Protocol-ReadValue:" + ex.ToString());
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
            /*
             *  '切换结果显示单位
                '255:W:OUNIT:KPA
                '001:F:OUNIT:OK
             */
            bool result = false;
            int intRetryCount = 0;
            int iReRead = 0;
            try
            {
                string strCmd = "255:W:OUNIT:" + strUnit + "\r\n";  // \r\n回车换行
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
                            // MessageBox.Show("DWSPT5W_ReadValue串口通讯失败");
                            GlobalPara.SaveFailLog("CONST211_ReadValue串口通讯失败");
                            return false;
                        }
                        intRetryCount = 0;
                        goto Retry;
                    }

                }
                while (m_locCOM.BytesToRead <= 14);
                Thread.Sleep(1);
                //'返回格式   001:F:MRMD:-000.001:KPA+回车  001:F:MRMD:-000.137:KPA
                string strBuf = m_locCOM.ReadExisting();
                if (strBuf.Substring(12, 2) == "OK")
                {                                  
                    result = true;
                }
                else
                {
                    MessageBox.Show("Const211_Protocol-SwitchUnit:真空度读取返回错误");
                }

            }
            catch (Exception ex)
            {
                MessageBox.Show("Const211_Protocol-SwitchUnit:" + ex.ToString());
            }

            return result;
        }

        public bool Zero(SerialPort m_locCOM)
        {
            lock (GlobalPara.lockobjectADAM4012)
            {
                bool result = false;
                try
                {
                    int intRetryCount = 0;
                    int iReRead = 0;
                    if (!m_locCOM.IsOpen)
                    {
                        m_locCOM.Open();
                    }
                    string strCmd = "255:W:OZERO:\r\n";  // \r\n回车换行
                Retry:
                    m_locCOM.DiscardInBuffer();  //清空串口接收缓冲区                   
                    m_locCOM.WriteLine(strCmd);
                    do
                    {                        
                        Thread.Sleep(10);
                        intRetryCount += 1;
                        if (intRetryCount > 50)
                        {
                            iReRead += 1;
                            if (iReRead > 3)
                            {                               
                                GlobalPara.SaveFailLog("CONST211_Zero串口通讯失败");
                                return false;
                            }
                            intRetryCount = 0;
                            goto Retry;
                        }

                    }
                    while (m_locCOM.BytesToRead <= 14);
                    Thread.Sleep(1);
                    //'返回格式   001:F:MRMD:-000.001:KPA+回车  001:F:OZERO:OK+回车
                    string strBuf = m_locCOM.ReadExisting();
                    if (strBuf.Substring(12, 2) == "OK")
                    {
                        result = true;
                    }
                    else
                    {
                        MessageBox.Show("Const211_Protocol-Zero:仪表清零返回错误");
                    }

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
