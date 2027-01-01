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
    public class ZW3414D:IElectricDev
    {
        //private SerialPort m_locCOM,
        private const string WD415_READ = "01031000000AC10D";
 
        public  bool ReadElecPara(SerialPort m_locCOM,ref tpZW3414DVals tpzw3414DVal)
        {
            Console.WriteLine("ReadElecPara");
            lock(GlobalPara.lockobjectZWD3414D)
            {
                bool result = false;
                int intRetryCount = 0;
                int iReRead = 0;
                try
                {
                    if (!m_locCOM.IsOpen) m_locCOM.Open();
                    string strCmd = WD415_READ;
                    byte[] btCmdOut = DataConvertUtility.HexStringToByte(strCmd);
                Retry:
                    m_locCOM.DiscardInBuffer();  //清空串口接收缓冲区
                    m_locCOM.Write(btCmdOut, 0, btCmdOut.Length);
                    do
                    {
                       // Application.DoEvents();
                        Thread.Sleep(10);
                        intRetryCount += 1;
                        if (intRetryCount > 50)
                        {
                            iReRead += 1;
                            if (iReRead > 3)
                            {
                                // MessageBox.Show("ZW3414D_ReadElecPara串口通讯失败");
                                GlobalPara.SaveFailLog("ZW3414D_ReadElecPara串口通讯失败");
                                return false;
                            }
                            intRetryCount = 0;
                            goto Retry;

                        }
                    }
                    while (m_locCOM.BytesToRead < 25);
                    Thread.Sleep(1);
                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);

                    if (btBuff[2] == 0x83)  //0x83起始寄存器地址或寄存器个数有误时报错
                    {
                        MessageBox.Show("ZW3414D_ReadElecPara：起始寄存器地址或寄存器个数有误");
                        return result;
                    }

                    byte[] btcrcsource = new byte[23];
                    for (int i = 0; i <= 22; i++)
                    {
                        btcrcsource[i] = btBuff[i];
                    }
                    byte[] btCrc = ModbusUtility.CalculateCrc(btcrcsource);
                    if (btCrc[0] == btBuff[23] && btCrc[1] == btBuff[24]) //正确返回数据
                    {
                        byte[] btVol = { btBuff[6], btBuff[5], btBuff[4], btBuff[3] };
                        byte[] btCur = { btBuff[10], btBuff[9], btBuff[8], btBuff[7] };
                        byte[] btPow = { btBuff[14], btBuff[13], btBuff[12], btBuff[11] };
                        byte[] btFre = { btBuff[22], btBuff[21], btBuff[20], btBuff[19] };  //ZW3414D功率寄存器位置和ZW415功率寄存器位置不同

                        tpzw3414DVal.Volt = BitConverter.ToSingle(btVol, 0);
                        tpzw3414DVal.Current = BitConverter.ToSingle(btCur, 0);
                        tpzw3414DVal.Power = BitConverter.ToSingle(btPow, 0);
                        tpzw3414DVal.Freqency = BitConverter.ToSingle(btFre, 0);

                        result = true;
                    }

                }
                catch (Exception ex)
                {
                    MessageBox.Show("ZW3414D_ReadElecPara:" + ex.ToString());
                }
                return result;
            }
           
        }
    }
}
