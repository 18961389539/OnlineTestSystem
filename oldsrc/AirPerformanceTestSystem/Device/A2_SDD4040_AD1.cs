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
   public class A2_SDD4040_AD1: IRpmDev
    {
       public static object lockobjectSDD4040 = new object();
       public static int RPMStartTime = 0;
       public static int RPMEndTime = 0;
        //public static 
        /// <summary>
        /// 写输出
        /// </summary>
        /// <param name="m_locCOM">串口号</param>
        /// <param name="intAddress">模块地址</param>
        /// <param name="intYNum">输出第几路</param>
        /// <param name="intOnOff">开关</param>
        /// <returns></returns>
        public static bool WriteSingleY(SerialPort m_locCOM, int intAddress, int intYNum, int intOnOff)
        {
            lock (lockobjectSDD4040)  //此程序和电参表共用一个串口，故用电参表读写锁
            {
                int RetryTestTimes = 0;
                bool result = true;
                int intYVal = 0;
                switch (intYNum)
                {
                    case 1:
                        intYVal = 64;
                        break;
                    case 2:
                        intYVal = 65;
                        break;
                    case 3:
                        intYVal = 66;
                        break;
                    case 4:
                        intYVal = 67;
                        break;
                }
                string strOnOff = "";
                if (intOnOff == 0)
                {
                    strOnOff = "0000";
                }
                else
                {
                    strOnOff = "FF00";
                }

                string strCmd = intAddress.ToString("X2") + "0500" + intYVal.ToString() + strOnOff;
                byte[] btTmp = DataConvertUtility.HexStringToByte(strCmd);
                byte[] btCrc = ModbusUtility.CalculateCrc(btTmp);
                byte[] btCmd = new byte[8];
                for (int i = 0; i < 6; i++)
                {
                    btCmd[i] = btTmp[i];
                }
                btCmd[6] = btCrc[0];
                btCmd[7] = btCrc[1];
                int intRetryCount = 0;
                try
                {
                Retry:
                    Thread.Sleep(50);  //此处加延时，防止线程重入时立即执行
                    if (!m_locCOM.IsOpen) m_locCOM.Open();
                    m_locCOM.DiscardInBuffer();//先丢弃之前接收的多余数据
                    m_locCOM.Write(btCmd, 0, 8);
                    do
                    {
                        //Application.DoEvents();
                        Thread.Sleep(10);
                        intRetryCount += 1;
                        if (intRetryCount > 50)
                        {
                            intRetryCount = 0;
                            RetryTestTimes += 1;
                            if (m_locCOM.BytesToRead >= 8) break;
                            if (RetryTestTimes >= 3)
                            {
                                GlobalPara.SaveFailLog("SDD4040_WriteSingleY串口通讯失败" + DateTime.Now.ToString() + "\r\n");
                                return false;
                            }
                            goto Retry;
                        }
                    }
                    while (m_locCOM.BytesToRead < 8);
                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);

                    for (int i = 0; i < 8; i++)
                    {
                        if (btBuff[i] != btCmd[i])
                            result = false;
                    }
                }
                catch (Exception ex)
                {
                    GlobalPara.SaveFailLog("SDD4040_WriteSingleY串口通讯失败" + ex.ToString());
                }
                return result;
            }

        }

        /// <summary>
        /// 多模块读取输入点状态
        /// </summary>
        /// <param name="m_locCOM">串口</param>
        /// <param name="intAddress">模块地址</param>
        /// <param name="tmpXStatus">输入点状态</param>
        /// <returns>bool值</returns>
        public static bool ReadSingleX(SerialPort m_locCOM, int intAddress, ref SDD4040XStatus tmpXStatus)
        {
            lock (lockobjectSDD4040)
            {
                int RetryTestTimes = 0;
                bool result = false;
                string strCmd = intAddress.ToString("X2") + "0200C80004";
                byte[] btTmp = DataConvertUtility.HexStringToByte(strCmd);
                byte[] btCrc = ModbusUtility.CalculateCrc(btTmp);
                byte[] btCmd = new byte[8];
                for (int i = 0; i < 6; i++)
                {
                    btCmd[i] = btTmp[i];
                }
                btCmd[6] = btCrc[0];
                btCmd[7] = btCrc[1];
                int intRetryCount = 0;
                try
                {
                Retry:
                    Thread.Sleep(50);
                    if (!m_locCOM.IsOpen) m_locCOM.Open();
                    m_locCOM.DiscardInBuffer();//先丢弃之前接收的多余数据
                    m_locCOM.Write(btCmd, 0, 8);
                    do
                    {
                        //Application.DoEvents();
                        Thread.Sleep(50);
                        intRetryCount += 1;
                        if (intRetryCount > 50)
                        {
                            intRetryCount = 0;
                            RetryTestTimes += 1;
                            if (m_locCOM.BytesToRead >= 6) break;
                            if (RetryTestTimes >= 3)
                            {
                                GlobalPara.SaveFailLog("SDD4040_ReadSingleX串口通讯失败" + DateTime.Now.ToString() + "\r\n");
                                return false;
                            }
                            goto Retry;
                        }
                    }
                    while (m_locCOM.BytesToRead < 6);
                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);
                    byte[] btcrcsource = new byte[4];
                    for (int i = 0; i < 4; i++)
                    {
                        btcrcsource[i] = btBuff[i];
                    }
                    btCrc = ModbusUtility.CalculateCrc(btcrcsource);

                    //btCrc[0] == btBuff[4] && btCrc[1] == btBuff[5]
                    if (btCrc[0] == btBuff[4] && btCrc[1] == btBuff[5]) //正确返回数据
                    {
                        int intBuf = (int)btBuff[3];
                        tmpXStatus.X4 = BitOperate.GetBitValue(intBuf, 3);  //此处0,1,2,3需要根据实际再调整，已测试20170129
                        tmpXStatus.X3 = BitOperate.GetBitValue(intBuf, 2);
                        tmpXStatus.X2 = BitOperate.GetBitValue(intBuf, 1);
                        tmpXStatus.X1 = BitOperate.GetBitValue(intBuf, 0);
                        result = true;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("SDD4040_ReadSingleX" + ex.ToString());
                }
                
                return result;
            }
        }
       /// <summary>
       /// 读取全部4路计数，返回值未确定，还不能用
       /// </summary>
       /// <param name="m_locCOM"></param>
       /// <param name="intAddress"></param>
       /// <param name="tmpPulse"></param>
       /// <returns></returns>
       public static bool ReadSinglePulse(SerialPort m_locCOM,int intAddress, ref SDD4040Pulse tmpPulse)
        {
            lock (lockobjectSDD4040)
            {
                int RetryTestTimes = 0;
                bool result = false;
                string strCmd = intAddress.ToString("X2") + "0201340004";
                byte[] btTmp = DataConvertUtility.HexStringToByte(strCmd);
                byte[] btCrc = ModbusUtility.CalculateCrc(btTmp);
                byte[] btCmd = new byte[8];
                for (int i = 0; i < 6; i++)
                {
                    btCmd[i] = btTmp[i];
                }
                btCmd[6] = btCrc[0];
                btCmd[7] = btCrc[1];
                int intRetryCount = 0;
                try
                {
                Retry:
                    Thread.Sleep(50);
                    if (!m_locCOM.IsOpen) m_locCOM.Open();
                    m_locCOM.DiscardInBuffer();//先丢弃之前接收的多余数据
                    m_locCOM.Write(btCmd, 0, 8);
                    do
                    {
                        //Application.DoEvents();
                        Thread.Sleep(50);
                        intRetryCount += 1;
                        if (intRetryCount > 50)
                        {
                            intRetryCount = 0;
                            RetryTestTimes += 1;
                            if (m_locCOM.BytesToRead >= 6) break;
                            if (RetryTestTimes >= 3)
                            {
                                GlobalPara.SaveFailLog("SDD4040_WriteSingleY串口通讯失败" + DateTime.Now.ToString() + "\r\n");
                                return false;
                            }
                            goto Retry;
                        }
                    }
                    while (m_locCOM.BytesToRead < 6);
                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);
                    byte[] btcrcsource = new byte[4];
                    for (int i = 0; i < 4; i++)
                    {
                        btcrcsource[i] = btBuff[i];
                    }
                    btCrc = ModbusUtility.CalculateCrc(btcrcsource);

                    //btCrc[0] == btBuff[4] && btCrc[1] == btBuff[5]
                    if (btCrc[0] == btBuff[4] && btCrc[1] == btBuff[5]) //正确返回数据
                    {
                        int intBuf = (int)btBuff[3];
                        //tmpXStatus.X4 = BitOperate.GetBitValue(intBuf, 3);  //此处0,1,2,3需要根据实际再调整，已测试20170129
                        //tmpXStatus.X3 = BitOperate.GetBitValue(intBuf, 2);
                        //tmpXStatus.X2 = BitOperate.GetBitValue(intBuf, 1);
                        //tmpXStatus.X1 = BitOperate.GetBitValue(intBuf, 0);
                        result = true;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("SDD4040_ReadSingleX" + ex.ToString());
                }

                return result;
            }
        }

       /*
        * Private Const SD4040_Clear = "010601340000C9F8"                                 '写单个DI脉冲计数
        * Private Const SD4040_READ1 = "010301340001C438"                                 '读1路计数器
        */
       /// <summary>
       /// 读取1路计数值
       /// </summary>
       /// <param name="m_locCOM"></param>
       /// <param name="intAddress"></param>
       /// <param name="XNum">输入第几路</param>
       /// <param name="uint16Pulse">计数值</param>
       /// <returns></returns>
       public bool ReadOnePulse(SerialPort m_locCOM,int intAddress,int XNum,ref UInt16 uint16Pulse)
       {
           lock(lockobjectSDD4040)
           {
               int RetryTestTimes = 0;
               bool result = false;
               string sXNum = "";
               switch(XNum)
               {
                   case 1:
                       sXNum = "0134";
                       break;
                   case 2:
                       sXNum = "0135";
                       break;
                   case 3:
                       sXNum = "0136";
                       break;
                   case 4:
                       sXNum = "0137";
                       break;
               }
               string strCmd = intAddress.ToString("X2") + "03"+sXNum+"0001";
               byte[] btTmp = DataConvertUtility.HexStringToByte(strCmd);
               byte[] btCrc = ModbusUtility.CalculateCrc(btTmp);
               byte[] btCmd = new byte[8];
               for (int i = 0; i < 6; i++)
               {
                   btCmd[i] = btTmp[i];
               }
               btCmd[6] = btCrc[0];
               btCmd[7] = btCrc[1];
               int intRetryCount = 0;
               try
               {
               Retry:
                   Thread.Sleep(50);
                   if (!m_locCOM.IsOpen) m_locCOM.Open();
                   m_locCOM.DiscardInBuffer();//先丢弃之前接收的多余数据
                   m_locCOM.Write(btCmd, 0, 8);
                    RPMEndTime = Environment.TickCount;
                   do
                   {
                       //Application.DoEvents();
                       Thread.Sleep(50);
                       intRetryCount += 1;
                       if (intRetryCount > 50)
                       {
                           intRetryCount = 0;
                           RetryTestTimes += 1;
                           if (m_locCOM.BytesToRead >= 7) break;
                           if (RetryTestTimes >= 3)
                           {
                               GlobalPara.SaveFailLog("SDD4040_ReadOnePulse串口通讯失败" + DateTime.Now.ToString() + "\r\n");
                               return false;
                           }
                           goto Retry;
                       }
                   }
                   while (m_locCOM.BytesToRead < 7);
                   int Len = m_locCOM.BytesToRead;
                   byte[] btBuff = new byte[Len];
                   m_locCOM.Read(btBuff, 0, Len);
                   byte[] btcrcsource = new byte[5];
                   for (int i = 0; i < 5; i++)
                   {
                       btcrcsource[i] = btBuff[i];
                   }
                   btCrc = ModbusUtility.CalculateCrc(btcrcsource);
                   if (btCrc[0] == btBuff[5] && btCrc[1] == btBuff[6]) //正确返回数据
                   {
                       byte[] tmpValue = { btBuff[4], btBuff[3] }; //此处顺序待验证
                       uint16Pulse = BitConverter.ToUInt16(tmpValue, 0);  
                       result = true;
                   }                  
               }
               catch (Exception ex)
               {
                   MessageBox.Show("SDD4040_ReadOnePulse" + ex.ToString());                  
               }

               return result;
           }
       }
       /// <summary>
       /// 写单路计数，手动清零时可用
       /// </summary>
       /// <param name="m_locCOM"></param>
       /// <param name="intAddress"></param>
       /// <param name="XNum"></param>
       /// <param name="uint16Pulse"></param>
       /// <returns></returns>
       public static bool WriteOnePulse(SerialPort m_locCOM,int intAddress,int XNum,UInt16 uint16Pulse)
       {
           lock (lockobjectSDD4040)
           {
               int RetryTestTimes = 0;
               bool result = false;
               string sXNum = "";
               switch (XNum)
               {
                   case 1:
                       sXNum = "0134";
                       break;
                   case 2:
                       sXNum = "0135";
                       break;
                   case 3:
                       sXNum = "0136";
                       break;
                   case 4:
                       sXNum = "0137";
                       break;
               }              
               string strCmd = intAddress.ToString("X2") + "06" + sXNum + uint16Pulse.ToString("X4");
               byte[] btTmp = DataConvertUtility.HexStringToByte(strCmd);
               byte[] btCrc = ModbusUtility.CalculateCrc(btTmp);
               byte[] btCmd = new byte[8];
               for (int i = 0; i < 6; i++)
               {
                   btCmd[i] = btTmp[i];
               }
               btCmd[6] = btCrc[0];
               btCmd[7] = btCrc[1];
               int intRetryCount = 0;
               try
               {
               Retry:
                   Thread.Sleep(50);
                   if (!m_locCOM.IsOpen) m_locCOM.Open();
                   m_locCOM.DiscardInBuffer();//先丢弃之前接收的多余数据
                   m_locCOM.Write(btCmd, 0, 8);
                   do
                   {
                       //Application.DoEvents();
                       Thread.Sleep(50);
                       intRetryCount += 1;
                       if (intRetryCount > 50)
                       {
                           intRetryCount = 0;
                           RetryTestTimes += 1;
                           if (m_locCOM.BytesToRead >= 8) break;
                           if (RetryTestTimes >= 3)
                           {
                               GlobalPara.SaveFailLog("SDD4040_WriteOnePulse串口通讯失败" + DateTime.Now.ToString() + "\r\n");
                               return false;
                           }
                           goto Retry;
                       }
                   }
                   while (m_locCOM.BytesToRead < 8);
                   int Len = m_locCOM.BytesToRead;
                   byte[] btBuff = new byte[Len];
                   m_locCOM.Read(btBuff, 0, Len);
                   byte[] btcrcsource = new byte[6];
                   for (int i = 0; i < 6; i++)
                   {
                       btcrcsource[i] = btBuff[i];
                   }
                   btCrc = ModbusUtility.CalculateCrc(btcrcsource);
                   if (btCrc[0] == btBuff[6] && btCrc[1] == btBuff[7]) //正确返回数据
                   {                     
                       result = true;
                   }
               }
               catch (Exception ex)
               {
                   MessageBox.Show("SDD4040_WriteOnePulse" + ex.ToString());
               }

               return result;
           }
       }

    }

    /// <summary>
    /// SDD4040输入状态
    /// </summary>
    public struct SDD4040XStatus
    {
        public bool X1;
        public bool X2;
        public bool X3;
        public bool X4;
    }
    /// <summary>
    /// SDD4040脉冲输入值
    /// </summary>
    public struct SDD4040Pulse
    {
        public long Pulse1;
        public long Pulse2;
        public long Pulse3;
        public long Pulse4;
    }
}
