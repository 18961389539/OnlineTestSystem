using Modbus.Utility;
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
    /// 青智871CX
    /// </summary>
    public class QZ871XC : IElectricDev
    {
        private const string READ_CMD = "01030100001045FA";
        /*
         * 01 03 20 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 92 7A 
         */
        public  bool ReadElecPara(SerialPort m_locCOM, ref tpZW3414DVals tpzw3414DVal)
        {
            Console.WriteLine("ReadElecPara");
            lock (GlobalPara.lockobjectZWD3414D)
            {
                bool result = false;
                int intRetryCount = 0;
                int iReRead = 0;
                try
                {
                    if (!m_locCOM.IsOpen) m_locCOM.Open();
                    string strCmd = READ_CMD;
                    byte[] btCmdOut = DataConvertUtility.HexStringToByte(strCmd);
                Retry:
                    m_locCOM.DiscardInBuffer();  //清空串口接收缓冲区
                    m_locCOM.Write(btCmdOut, 0, btCmdOut.Length);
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
                                GlobalPara.SaveFailLog("QZ871XC_ReadElecPara串口通讯失败");
                                return false;
                            }
                            intRetryCount = 0;
                            goto Retry;

                        }
                    }
                    while (m_locCOM.BytesToRead < 37);
                    Thread.Sleep(1);
                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);

                    if (btBuff[2] == 0x83)  //0x83起始寄存器地址或寄存器个数有误时报错
                    {
                        MessageBox.Show("QZ871XC_ReadElecPara：起始寄存器地址或寄存器个数有误");
                        return result;
                    }

                    byte[] btcrcsource = new byte[35];
                    for (int i = 0; i <= 34; i++)
                    {
                        btcrcsource[i] = btBuff[i];
                    }
                    byte[] btCrc = ModbusUtility.CalculateCrc(btcrcsource);
                    if (btCrc[0] == btBuff[35] && btCrc[1] == btBuff[36]) //正确返回数据
                    {
                        byte[] btVol = { btBuff[6], btBuff[5], btBuff[4], btBuff[3] };
                        byte[] btCur = { btBuff[10], btBuff[9], btBuff[8], btBuff[7] };
                        byte[] btPow = { btBuff[14], btBuff[13], btBuff[12], btBuff[11] };
                        byte[] btFre = { btBuff[34], btBuff[33], btBuff[32], btBuff[31] };  

                        tpzw3414DVal.Volt = BitConverter.ToSingle(btVol, 0);
                        tpzw3414DVal.Current = BitConverter.ToSingle(btCur, 0);
                        tpzw3414DVal.Power = BitConverter.ToSingle(btPow, 0);
                        tpzw3414DVal.Freqency = BitConverter.ToSingle(btFre, 0);

                        result = true;
                    }

                }
                catch (Exception ex)
                {
                    MessageBox.Show("QZ871XC_ReadElecPara:" + ex.ToString());
                }
                return result;
            }

        }
    }
}
