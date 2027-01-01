using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using System.IO.Ports;
using System.IO;
using Modbus.Utility;
using System.Threading;
using System.Windows.Forms;

namespace AirPerformanceTestSystem.InstrumentCommunication
{
    /// <summary>
    /// 模拟量采集模块，用来采集横河负压表模拟电流输出，再转化为负压值
    /// </summary>
    public class ZL_524
    {
      /// <summary>
      /// 写入被读仪表量程上下限，最大支持65536
      /// </summary>
      /// <param name="m_locCOM">串口</param>
      /// <param name="int16UpLimit">上限</param>
      /// <param name="int16DownLimit">下限</param>
      /// <returns></returns>
        public static bool ZL_524_WriteDownLimit(SerialPort m_locCOM,Int16 int16DownLimit)
        {
            byte[] btCmd = new byte[8];
            btCmd[0] = 0x01; //站号
            btCmd[1] = 0x06;  //功能码
            btCmd[2] = 0x00;  //寄存器地址高位  下限寄存器0018
            btCmd[3] = 0x12; //寄存器地址位  下限寄存器0018

            byte[] btCMDbuf = BitConverter.GetBytes(int16DownLimit);  //此处需要注意btCMDbuf[0]和btCMDbuf[1]高低位问题

            btCmd[4] = btCMDbuf[0]; //int16DownLimit高位  此处需要注意btCMDbuf[0]还是btCMDbuf[1]
            btCmd[5] = btCMDbuf[1];  //int16DownLimit低位

            byte[] btTmp = new byte[6];
            for(int i=0;i<6;i++)
            {
                btTmp[i] = btCmd[i];
            }
            byte[] btCrc = ModbusUtility.CalculateCrc(btTmp);
            btCmd[6] = btCrc[0];
            btCmd[7] = btCrc[1];
            try
            {               
                if (!m_locCOM.IsOpen) m_locCOM.Open();
                m_locCOM.Write(btCmd, 0, 8);
                do
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                while (m_locCOM.BytesToRead <= 8);
                int Len = m_locCOM.BytesToRead;
                byte[] btBuff = new byte[Len];
                m_locCOM.Read(btBuff, 0, Len);
                if(btBuff==btCmd)
                {
                    return true;
                }
                else
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("ZL_524_WriteDownLimit:" + ex.ToString());
                return false;
            }          
         
        }


        public static bool ZL_524_WriteUpLimit(SerialPort m_locCOM,Int16 int16UpLimit )
        {
            byte[] btCmd = new byte[8];
            btCmd[0] = 0x01; //站号
            btCmd[1] = 0x06;  //功能码
            btCmd[2] = 0x00;  //寄存器地址高位  下限寄存器40019
            btCmd[3] = 0x13; //寄存器地址位  下限寄存器40019

            byte[] btCMDbuf = BitConverter.GetBytes(int16UpLimit);  //此处需要注意btCMDbuf[0]和btCMDbuf[1]高低位问题

            btCmd[4] = btCMDbuf[0]; //int16DownLimit高位  此处需要注意btCMDbuf[0]还是btCMDbuf[1]
            btCmd[5] = btCMDbuf[1];  //int16DownLimit低位

            byte[] btTmp = new byte[6];
            for (int i = 0; i < 6; i++)
            {
                btTmp[i] = btCmd[i];
            }
            byte[] btCrc = ModbusUtility.CalculateCrc(btTmp);
            btCmd[6] = btCrc[0];
            btCmd[7] = btCrc[1];
            try
            {
                if (!m_locCOM.IsOpen) m_locCOM.Open();
                m_locCOM.Write(btCmd, 0, 8);
                do
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                while (m_locCOM.BytesToRead <= 8);
                int Len = m_locCOM.BytesToRead;
                byte[] btBuff = new byte[Len];
                m_locCOM.Read(btBuff, 0, Len);
                if (btBuff == btCmd)
                {
                    return true;
                }
                else
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("ZL_524_WriteUp:" + ex.ToString());
                return false;
            }          
        }
        /// <summary>
        /// 读取数值
        /// </summary>
        /// <param name="m_locCOM">串口</param>
        /// <param name="intXNum">第几路输入</param>
        /// <param name="dVacuumVal">读取到的值</param>
        /// <returns></returns>
        public static bool ZL_524_Read(SerialPort m_locCOM, int intXNum, double dVacuumVal)
        {
            /*
             * 寄存器地址40005 --第一路输入
             * 寄存器地址40006 --第二路输入
             * 寄存器地址40007 --第三路输入
             * 寄存器地址40008 --第四路输入
             * 读寄存器格式 02     03     0000      0002   C43B 
             *            设备号 读功能 寄存器地址  数量  CRC16校验
             * 返回数据  02    03     04    01 32 02 2A    E9 BF
             *        设备号 读功能 字节数      数据     CRC16校验
             */
            bool result = false;
            byte[] btCmd = new byte[8];
            btCmd[0] = 0x01; //站号
            btCmd[1] = 0x03;  //功能码
            btCmd[2] = 0x00;  //寄存器地址高位  下限寄存器0018
            switch (intXNum)
            {
                case 1:
                    btCmd[3] = 0x04;   //寄存器地址低位 ,说明书从05开始，有误，实际调试从04开始
                    break;
                case 2:
                    btCmd[3] = 0x05;
                    break;
                case 3:
                    btCmd[3] = 0x06;
                    break;
                case 4:
                    btCmd[3] = 0x07;
                    break;
            }            
            btCmd[4] = 0x00; //int16DownLimit高位
            btCmd[5] = 0x01;  //int16DownLimit低位

            byte[] btTmp = new byte[6];
            for (int i = 0; i < 6; i++)
            {
                btTmp[i] = btCmd[i];
            }
            byte[] btCrc = ModbusUtility.CalculateCrc(btTmp);
            btCmd[6] = btCrc[0];
            btCmd[7] = btCrc[1];
            try
            {
                if (!m_locCOM.IsOpen) m_locCOM.Open();
                m_locCOM.Write(btCmd, 0, 8);
                do
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                while (m_locCOM.BytesToRead <= 8);
                int Len = m_locCOM.BytesToRead;
                byte[] btBuff = new byte[Len];
                m_locCOM.Read(btBuff, 0, Len);

                byte[] btValue = { btBuff[4], btBuff[3] };                             
                int intBuf = BitConverter.ToInt32(btValue, 0);
                ZL_524_SwitchValue(intBuf, dVacuumVal);
                result = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("ZL_524_Read" + ex.ToString());
                return false;
            }
            return result;
        }

        private static bool ZL_524_SwitchValue(int intInitialValue,double douTargetValue)
        {
            int intTargetVlaueLow=-50; //负压表量程下限
            int intTargetValueHigh=0;  //负压表量程上限
            int intInitialValueLow = 4;  //负压表模拟电流下限
            int intInitialValueHigh = 20;  //负压表模拟电流上限

            int intTargetRange = intTargetValueHigh - intTargetVlaueLow;
            int intInitialRange = intInitialValueHigh - intInitialValueLow;

            douTargetValue = intTargetRange * ((intInitialValue / 1000) / intInitialRange);

            return true;
        }

    }
}
