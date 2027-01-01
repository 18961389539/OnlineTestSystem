using Modbus.Extensions;
using Modbus.Utility;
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
    /// 美恩斯直流电源
    /// </summary>
    public class MAINSDC : IPowerDev
    {
        /// <summary>
        /// 启动关闭电压输出
        /// </summary>
        /// <param name="m_locCOM"></param>
        /// <param name="OnOff"></param>
        /// <returns></returns>
        public bool PowerOutPut(SerialPort m_locCOM, bool OnOff)
        {
            int intRetryCount = 0;
            int iReRead = 0;
            lock (GlobalPara.lockobjectDCPOWER)
            {
                bool result = false;
                try
                {
                    if (!m_locCOM.IsOpen)
                    {
                        m_locCOM.Open();
                    }
                    string strOnOff = OnOff ? "FFFF" : "0000";                   
                    string strCmd = "010607E0" + strOnOff;
                    byte[] btTmp = DataConvertUtility.HexStringToByte(strCmd);
                    byte[] btCrc = ModbusUtility.CalculateCrc(btTmp);
                    byte[] btCmd = new byte[8];
                    for (int i = 0; i < 6; i++)
                    {
                        btCmd[i] = btTmp[i];
                    }
                    btCmd[6] = btCrc[0];
                    btCmd[7] = btCrc[1];
                //返回格式
                //01 04 04 0e d8 01 00 78 c7
                Retry:
                    m_locCOM.DiscardInBuffer();  //清空串口接收缓冲区
                    m_locCOM.Write(btCmd, 0, btCmd.Length);
                    do
                    {
                        Thread.Sleep(10);
                        intRetryCount += 1;
                        if (intRetryCount > 50)
                        {
                            iReRead += 1;
                            if (iReRead > 3)
                            {
                                GlobalPara.SaveFailLog("MAINSDC_PowerOutPut串口通讯失败");
                                return false;
                            }
                            intRetryCount = 0;
                            goto Retry;
                        }
                    }
                    while (m_locCOM.BytesToRead < 8);
                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);
                    if (btBuff[1] == 0x06)
                    {
                        result = true;
                    }
                }
                catch (Exception ex)
                {
                    GlobalPara.SaveFailLog(ex.ToString());
                }
                return result;
            }
        }

        public bool ReadCurOutVol(SerialPort m_locCOM, int iDecimalPlaces, ref float fV)
        {
            int intRetryCount = 0;
            int iReRead = 0;
            lock (GlobalPara.lockobjectDCPOWER)
            {
                bool result = false;
                try
                {
                    if (!m_locCOM.IsOpen)
                    {
                        m_locCOM.Open();
                    }
                    //读取实际输出电压电流
                    string strCmd = "010403E80002F1BB";
                    byte[] btCmd=DataConvertUtility.HexStringToByte(strCmd);
                //返回格式
                //01 04 04 0e d8 01 00 78 c7
                Retry:
                    m_locCOM.DiscardInBuffer();  //清空串口接收缓冲区
                    m_locCOM.Write(btCmd,0,btCmd.Length);
                    do
                    {                      
                        Thread.Sleep(10);
                        intRetryCount += 1;
                        if (intRetryCount > 50)
                        {
                            iReRead += 1;
                            if (iReRead > 3)
                            {
                                GlobalPara.SaveFailLog("MAINSDC_ReadTargetVol串口通讯失败");
                                return false;
                            }
                            intRetryCount = 0;
                            goto Retry;
                        }
                    }
                    while (m_locCOM.BytesToRead < 9);
                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);
                    ushort val = (ushort)(btBuff[3]<<8 | btBuff[4]);                                           
                    fV = (float)(val*1.0/Math.Pow(10,iDecimalPlaces));                      
                    result = true;
                }
                catch (Exception ex)
                {
                    GlobalPara.SaveFailLog(ex.ToString());
                }
                return result;
            }
           
        }

        public bool SetTargetVol(SerialPort m_locCOM, int iDecimalPlaces, float fV)
        {
            int intRetryCount = 0;
            int iReRead = 0;
            lock (GlobalPara.lockobjectDCPOWER)
            {
                bool result = false;
                try
                {
                    if (!m_locCOM.IsOpen)
                    {
                        m_locCOM.Open();
                    }
                    ushort val=(ushort)(fV*Math.Pow(10,iDecimalPlaces));
                    //写目标电压
                    string strCmd = "010607D1"+val.ToString("X4");
                    byte[] btTmp = DataConvertUtility.HexStringToByte(strCmd);
                    byte[] btCrc = ModbusUtility.CalculateCrc(btTmp);
                    byte[] btCmd = new byte[8];
                    for (int i = 0; i < 6; i++)
                    {
                        btCmd[i] = btTmp[i];
                    }
                    btCmd[6] = btCrc[0];
                    btCmd[7] = btCrc[1];
                //返回格式
                //01 04 04 0e d8 01 00 78 c7
                Retry:
                    m_locCOM.DiscardInBuffer();  //清空串口接收缓冲区
                    m_locCOM.Write(btCmd, 0, btCmd.Length);
                    do
                    {
                        Thread.Sleep(10);
                        intRetryCount += 1;
                        if (intRetryCount > 50)
                        {
                            iReRead += 1;
                            if (iReRead > 3)
                            {
                                GlobalPara.SaveFailLog("MAINSDC_SetTargetVol串口通讯失败");
                                return false;
                            }
                            intRetryCount = 0;
                            goto Retry;
                        }
                    }
                    while (m_locCOM.BytesToRead < 8);
                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);
                    if (btBuff[1]==0x06)
                    {
                        result = true;
                    }                    
                }
                catch (Exception ex)
                {
                    GlobalPara.SaveFailLog(ex.ToString());
                }
                return result;
            }
        }
    }
}
