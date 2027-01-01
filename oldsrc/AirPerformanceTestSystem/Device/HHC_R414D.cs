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
    public class HHC_R414D
    {
        #region 模块说明
        /* 
            '    波特率 9600，一位起始位，8 个数据位，一个停止位，无效验位。默认通信地址 0x01。协议符合 MODBUS RTU 规范。
            '    指令详解（以地址 01 为例,指令是 16 进制）
            '1   读取开关量输入
            '    发送指令格式：地址（1 字节）+命令（一字节）+寄存器地址（两字节）+
            '    数据域（两字节）+CRC 校验码（两字节）。
            '    数据返回格式：地址（1 字节）+命令（一字节）+返回字节数（1 字节）+
            '    返回的数据（一字节）+CRC 校验码（两字节）
            '    发送：01 02 00 20 00 04 78 03  
            '    返回：01 02 01 0F E1 8c
            '    返回 0F,本模块只用低 4 位,只关心低四位。从第一位到第 4 位分别表示开
            '    关量输入 INPUT1 到 INPUT4 的状态，当有开关量输入信号时，相应的位为 0，假
            '    如第一路开关量有输入，其它路没有开关量输入，这个值为 0E。
            '2   、控制继电器输出.
            '2.1 一次控制单个继电器动作（假定模块地址为 01）
            '    开第一路 01 05 00 10 FF 00 8D FF
            '    开第二路 01 05 00 11 FF 00 DC 3F
            '    开第三路 01 05 00 12 FF 00 2C 3F
            '    开第四路 01 05 00 13 FF 00 7D FF
            '    关第一路 01 05 00 10 00 00 CC 0F
            '    关第二路 01 05 00 11 00 00 9D CF
            '    关第三路 01 05 00 12 00 00 6D CF
            '    关第四路 01 05 00 13 00 00 3C 0F
            '    上面命令的返回的命令就是发送的命令

            '2.2 一次操作所有继电器动作
            '    开全部 01 0F 00 10 00 04 01 0F BF 51
            '    关全部 01 0F 00 10 00 04 01 00 FF 55
            '    置一二路开，置三四路关 01 0F 00 10 00 04 01 03 BF 54
            '    置一二路关, 置三四路开 01 0F 00 10 00 04 01 0C FF 50
            '    上面命令返回都是 01 0F 00 10 00 04 55 CD
         *  '3、读取继电器输出状态
                发送指令格式：地址（1 字节）+命令（一字节）+寄存器地址（两字节）+数据域（两
                字节）+CRC 校验码（两字节）。
                数据返回格式：地址（1 字节）+命令（一字节）+返回字节数（1 字节）+返回的数据（一字
                节）+CRC 校验码（两字节）
                发送：01 01 00 10 00 04 3c 0c
                返回：01 01 01 00 51 88
                返回 00,输出继电器的状态,0 为断开,1 为吸合.本模块只用低 4 位,只关心低四位。
         *  '4、设定模块地址指令格式：00 06 00 01 00+地址（一字节，这个字节的地址表示设备修改后的地址是这
                个）+CRC 校验（两字节）
                将设备地址改为 01： 00 06 00 01 00 01 18 1b
                将设备地址改为 02： 00 06 00 01 00 02 58 1a
             5、修改波特率
                修改波特率为 1200：发送 00 06 00 02 00 01 e8 1b
                修改波特率为 2400：发送 00 06 00 02 00 02 a8 1a
                修改波特率为 4800：发送 00 06 00 02 00 03 69 da
                修改波特率为 9600：发送 00 06 00 02 00 04 28 18
                修改波特率为 19200 发送 00 06 00 02 00 05 e9 d8
                修改成功后，会发返相同的数据，然后给设备重新上电，即完成修改，当波特率忘记是那
                一个了，可以分别设置串口收发工具的波特率从 1200 至 19200 分别发送指令测试。
        */
        #endregion
        #region 写Y输出命令
        private const string R4I4D_ON1 = "01050010FF008DFF";                                                       //'开第一路
        private const string R4I4D_ON2 = "01050011FF00DC3F"   ;                                                    // '开第二路
        private const string R4I4D_ON3 = "01050012FF002C3F" ;                                                      // '开第三路
        private const string R4I4D_ON4 = "01050013FF007DFF"  ;                                                     // '开第四路
        private const string R4I4D_OFF1 = "010500100000CC0F";                                                      // '关第一路
        private const string R4I4D_OFF2 = "0105001100009DCF" ;                                                     // '关第二路
        private const string R4I4D_OFF3 = "0105001200006DCF" ;                                                     // '关第三路
        private const string R4I4D_OFF4 = "0105001300003C0F" ;                                                     // '关第四路
        private const string R4I4D_ONALL = "010F00100004010FBF51";                                                // '全开
        private const string R4I4D_OFFALL = "010F001000040100FF55";                                                // '全关
        private const string R4I4D_ON12OFF34 = "010F001000040103BF54";                                             // '开一、二路，关三、四路
        private const string R4I4D_OFF12ON34 = "010F00100004010CFF50";                                             // '关一、二路，开三、四路
        #endregion
        #region 读取X输入状态,Y输出状态
        private const string R4I4D_XStatus = "0102002000047803";   //读取X输入状态，一次读4路
        private const string R4I4D_YStatus = "0101001000043c0c";   //读取Y输出状态，一次读4路
        #endregion
        #region 设置波特率
        private const string R4I4D_Rate1200 = "000600020001e81b";
        private const string R4I4D_Rate2400 = "000600020002a81a";
        private const string R4I4D_Rate4800 = "00060002000369da";
        private const string R4I4D_Rate9600 = "0006000200042818";
        private const string R4I4D_Rate19200 = "000600020005e9d8";
        #endregion

        /// <summary>
        /// 写输出操作
        /// </summary>
        /// <param name="m_locCOM">串口控件</param>
        /// <param name="intIONum">输出第几路
        /// 1-4第一路到第四路；5同时操作所有4路；6操作1和2,3和4两两同时动作</param>
        /// 
        /// <param name="intOnOff">开、关动作</param>
        /// <returns>bool命令执行成功与否</returns>
        public static bool WriteYOnOff(SerialPort m_locCOM, int intIONum, int intOnOff)
        {
            lock (GlobalPara.lockobjectR4I4D)  //此程序和电参表共用一个串口，故用电参表读写锁
            {
                bool result = false;
                int intRetryCount = 0;
                int iReRead = 0;
                try
                {
                    if (!m_locCOM.IsOpen) m_locCOM.Open();
                    string strCmd = "";
                    switch (intIONum)
                    {
                        #region 选择指令
                        case 1:
                            if (intOnOff == 0)
                            {
                                strCmd = R4I4D_OFF1;
                            }
                            else
                            {
                                strCmd = R4I4D_ON1;
                            }
                            break;
                        case 2:
                            if (intOnOff == 0)
                            {
                                strCmd = R4I4D_OFF2;
                            }
                            else
                            {
                                strCmd = R4I4D_ON2;
                            }
                            break;
                        case 3:
                            if (intOnOff == 0)
                            {
                                strCmd = R4I4D_OFF3;
                            }
                            else
                            {
                                strCmd = R4I4D_ON3;
                            }
                            break;
                        case 4:
                            if (intOnOff == 0)
                            {
                                strCmd = R4I4D_OFF4;
                            }
                            else
                            {
                                strCmd = R4I4D_ON4;
                            }
                            break;
                        case 5:
                            if (intOnOff == 0)
                            {
                                strCmd = R4I4D_OFFALL;
                            }
                            else
                            {
                                strCmd = R4I4D_ONALL;
                            }
                            break;
                        case 6:
                            if (intIONum == 0)
                            {
                                strCmd = R4I4D_OFF12ON34;  //置一二路关，置三四路开
                            }
                            else
                            {
                                strCmd = R4I4D_ON12OFF34;  //置一二路开，置三四路关
                            }
                            break;
                        default:
                            MessageBox.Show("超出输出路数，最大支持4路单输出，和1路全输出 + \r\n + intIoNum范围：1-5");
                            break;
                        #endregion
                    }
                    byte[] byteOutPut = DataConvertUtility.HexStringToByte(strCmd);
                Retry:
                    m_locCOM.DiscardInBuffer();  //清空串口接收缓冲区
                    m_locCOM.Write(byteOutPut, 0, byteOutPut.Length);
                    do
                    {
                        //Application.DoEvents();
                        Thread.Sleep(10);
                        intRetryCount += 1;
                        if (intRetryCount >= 50)
                        {
                            iReRead += 1;
                            if (iReRead > 3)
                            {
                                //MessageBox.Show("HHC_R4I4D_WriteYOnOff未收到返回信息");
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
                    //intIONum值：1-4正确应答：各自发送的命令 例如01050010FF008DFF
                    //5和6正确应答： 010F0010000455CD
                    byte[] btIo5 = DataConvertUtility.HexStringToByte("010F0010000455CD");
                    if (intIONum == 5 || intIONum == 6)
                    {
                        for (int i = 0; i <= 7; i++)
                        {
                            if (btBuff[i] == btIo5[i])
                            {
                                result = true;
                            }
                        }
                    }
                    else
                    {
                        for (int i = 0; i <= 7; i++)
                        {
                            if (btBuff[i] == byteOutPut[i])
                            {
                                result = true;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("HHC_R414D_Protocol_WriteYOnOff:" + ex.ToString());
                }
                return result;
            }
        }

        /// <summary>
        /// 读输出状态，查看输出是否成功
        /// </summary>
        /// <param name="boolStatus1">第一路开、关状态</param>
        /// <param name="boolStatus2">第二路开、关状态</param>
        /// <param name="boolStatus3">第三路开、关状态</param>
        /// <param name="boolStatus4">第四路开、关状态</param>
        /// <returns>bool命令执行成功与否</returns>
        public static bool ReadYOnOff(SerialPort m_locCOM, bool boolStatus1, bool boolStatus2, bool boolStatus3, bool boolStatus4)
        {
            lock (GlobalPara.lockobjectR4I4D)  //此程序和电参表共用一个串口，故用电参表读写锁
            {
                //返回：01 01 01 00 51 88
                bool result = false;

                try
                {
                    byte[] btCmd = DataConvertUtility.HexStringToByte(R4I4D_YStatus);
                    m_locCOM.DiscardInBuffer();
                    m_locCOM.Write(btCmd, 0, 8);
                    do
                    {
                        //Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    while (m_locCOM.BytesToRead < 8);
                    int Len = m_locCOM.BytesToRead;
                    byte[] btBuff = new byte[Len];
                    m_locCOM.Read(btBuff, 0, Len);
                    byte[] btcrcsource = new byte[5];
                    for (int i = 0; i <= 5; i++)
                    {
                        btcrcsource[i] = btBuff[i];
                    }
                    byte[] btCrc = ModbusUtility.CalculateCrc(btcrcsource);

                    if (btCrc[0] == btBuff[6] && btCrc[1] == btBuff[7]) //正确返回数据
                    {
                        int intBuf = (int)btBuff[5];
                        boolStatus1 = BitOperate.GetBitValue(intBuf, 0);  //此处0,1,2,3需要根据实际再调整，还没测试
                        boolStatus2 = BitOperate.GetBitValue(intBuf, 1);
                        boolStatus3 = BitOperate.GetBitValue(intBuf, 2);
                        boolStatus4 = BitOperate.GetBitValue(intBuf, 3);
                        result = true;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("HHC_R414D_Protocol_ReadYOnOff:" + ex.ToString());
                }
                return result;
            }
        }


        /// <summary>
        /// 多模块读取输入点状态
        /// </summary>
        /// <param name="m_locCOM">串口</param>
        /// <param name="intAddress">模块地址</param>
        /// <param name="intXNum">输入点</param>
        /// <param name="tmpXStatus">输入点状态</param>
        /// <returns>bool值</returns>
        public static bool ReadSingleX(SerialPort m_locCOM, int intAddress, int intXNum, ref tpR4I4DXStatus tmpXStatus)
        {
            lock (GlobalPara.lockobjectR4I4D)  //此程序和电参表共用一个串口，故用电参表读写锁
            {
                bool result = false;
                string strCmd = intAddress.ToString("X2") + "0200200004";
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
                int iReRead = 0;
                try
                {
                    Thread.Sleep(50);
                    if (!m_locCOM.IsOpen) m_locCOM.Open();
                Retry:
                    m_locCOM.DiscardInBuffer();//先丢弃之前接收的多余数据
                    m_locCOM.Write(btCmd, 0, 8);
                    do
                    {
                        //Application.DoEvents();
                        Thread.Sleep(20);
                        intRetryCount += 1;
                        if (intRetryCount > 50)
                        {
                            iReRead += 1;
                            if (iReRead > 3)
                            {
                                //MessageBox.Show("HHC_R414D_ReadSingleX串口通讯失败");
                                GlobalPara.SaveFailLog("HHC_R414D_ReadSingleX串口通讯失败");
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
                        tmpXStatus.bX4 = BitOperate.GetBitValue(intBuf, 3);  //此处0,1,2,3需要根据实际再调整，已测试20170129
                        tmpXStatus.bX3 = BitOperate.GetBitValue(intBuf, 2);
                        tmpXStatus.bX2 = BitOperate.GetBitValue(intBuf, 1);
                        tmpXStatus.bX1 = BitOperate.GetBitValue(intBuf, 0);

                        switch (intXNum % 4)
                        {
                            case 0:
                                tmpXStatus.bXVal = tmpXStatus.bX4;
                                break;
                            case 1:
                                tmpXStatus.bXVal = tmpXStatus.bX1;
                                break;
                            case 2:
                                tmpXStatus.bXVal = tmpXStatus.bX2;
                                break;
                            case 3:
                                tmpXStatus.bXVal = tmpXStatus.bX3;
                                break;
                        }

                        result = true;
                    }
                }
                catch (Exception ex)
                {

                    GlobalPara.SaveFailLog("HHC_R414D_Protocol_ReadMulityX:" + ex.ToString());
                }

                return result;
            }
      
        }

        private static int FindSequence(List<byte> array, int start, byte[] sequence)
        {
            if (array == null || sequence == null)
            {
                return -1;
            }

            int end = array.Count - sequence.Length; // past here no match is possible
            byte firstByte = sequence[0]; // cached to tell compiler there's no aliasing

            while (start <= end)
            {
                // scan for first byte only. compiler-friendly.
                if (array[start] == firstByte)
                {
                    // scan for rest of sequence
                    for (int offset = 1; offset < sequence.Length; ++offset)
                    {
                        if (array[start + offset] != sequence[offset])
                        {
                            break; // mismatch? continue scanning with next byte
                        }
                        else if (offset == sequence.Length - 1)
                        {
                            return start; // all bytes matched!
                        }
                    }
                }
                ++start;
            }

            // end of array reached without match
            return -1;
        }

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
            lock (GlobalPara.lockobjectR4I4D)  //此程序和电参表共用一个串口，故用电参表读写锁
            {
                int RetryTestTimes = 0;
                bool result = true;
                int intYVal = 0;
                switch (intYNum)
                {
                    case 1:
                        intYVal = 10;
                        break;
                    case 2:
                        intYVal = 11;
                        break;
                    case 3:
                        intYVal = 12;
                        break;
                    case 4:
                        intYVal = 13;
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
                    List<byte> cache_all_read_bytes = new List<byte>();
                Retry:
                    Thread.Sleep(50);  //此处加延时，防止线程重入时立即执行
                    if (!m_locCOM.IsOpen) m_locCOM.Open();
                    // m_locCOM.DiscardInBuffer();//先丢弃之前接收的多余数据
                    m_locCOM.Write(btCmd, 0, 8);
                    DateTime start = DateTime.Now;
                    TimeSpan elapsed = TimeSpan.Zero;
                    while (elapsed.TotalMilliseconds < 500)
                    {
                        int read_num = m_locCOM.BytesToRead;
                        if (read_num > 0)
                        {
                            byte[] data = new byte[read_num];
                            try { 
                                m_locCOM.Read(data, 0, read_num);
                            }
                            catch (Exception exp)
                            {
                                Console.WriteLine("Read Error");
                            }
                            cache_all_read_bytes.AddRange(data);
                        }
                        Thread.Sleep(10);
                        elapsed = DateTime.Now - start;
                    }

                    RetryTestTimes += 1;
                    int ret = FindSequence(cache_all_read_bytes, 0, btCmd);
                    if (ret == -1)
                    {
                        if (RetryTestTimes >= 3)
                        {
                            byte[] head_body = new byte[6];
                            for (int i = 0; i < 6; i++)
                            {
                                head_body[i] = btCmd[i];
                            }
                            ret = FindSequence(cache_all_read_bytes, 0, head_body);
                            if (ret == -1)
                            {
                                result = false;
                            }
                        }
                        else
                        {
                            goto Retry;
                        }
                    }
                    /* Old Code
                    do
                    {
                        Application.DoEvents();
                        Thread.Sleep(10);
                        intRetryCount += 1;
                        if (intRetryCount > 50)
                        {
                            intRetryCount = 0;
                            RetryTestTimes += 1;
                            if (m_locCOM.BytesToRead >= 8)
                            {
                                break;
                            }
                            if (RetryTestTimes >= 3)
                            {
                                GlobalPara.SaveFailLog("R4I4D_WriteSingleY串口通讯失败" + DateTime.Now.ToString() + "\r\n");
                                return false;
                            }
                            goto Retry;
                        } else {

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
                     * */
                }
                catch (Exception ex)
                {
                    GlobalPara.SaveFailLog("R4I4D_WriteSingleY串口通讯失败" + ex.ToString());
                }
                return result;
            }

        }
        /// <summary>
        /// 读输入状态
        /// </summary>
        /// <param name="boolStatus1">第一路开、关状态</param>
        /// <param name="boolStatus2">第二路开、关状态</param>
        /// <param name="boolStatus3">第三路开、关状态</param>
        /// <param name="boolStatus4">第四路开、关状态</param>
        /// <returns>bool命令执行成功与否</returns>
        public static bool ReadXOnOff(SerialPort m_locCOM,bool boolStatus1, bool boolStatus2, bool boolStatus3, bool boolStatus4)
        {
            lock (GlobalPara.lockobjectR4I4D)  //此程序和电参表共用一个串口，故用电参表读写锁
            {
                // 返回：01 02 01 0F E1 8c
                bool result = false;
                //R4I4D_XStatus
                try
                {
                    byte[] btCmd = DataConvertUtility.HexStringToByte(R4I4D_XStatus);
                    if (!m_locCOM.IsOpen) m_locCOM.Open();
                    m_locCOM.DiscardInBuffer();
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
                    byte[] btcrcsource = new byte[6];
                    for (int i = 0; i <= 5; i++)
                    {
                        btcrcsource[i] = btBuff[i];
                    }
                    byte[] btCrc = ModbusUtility.CalculateCrc(btcrcsource);

                    if (btCrc[0] == btBuff[6] && btCrc[1] == btBuff[7]) //正确返回数据
                    {
                        int intBuf = (int)btBuff[5];
                        boolStatus1 = BitOperate.GetBitValue(intBuf, 0);  //此处0,1,2,3需要根据实际再调整，还没测试
                        boolStatus2 = BitOperate.GetBitValue(intBuf, 1);
                        boolStatus3 = BitOperate.GetBitValue(intBuf, 2);
                        boolStatus4 = BitOperate.GetBitValue(intBuf, 3);
                        result = true;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("HHC_R414D_Protocol_ReadXOnOff" + ex.ToString());
                }
                return result;
            }
        }
        /// <summary>
        /// 修改模块通讯地址
        /// </summary>
        /// <param name="intNumAddress">需要设置的地址号</param>
        /// <returns>命令执行成功与否</returns>
        public static bool ModifyModelAddress(SerialPort m_locCOM,int intNumAddress)
        {
            //00 06 00 01 00+地址（一字节，这个字节的地址表示设备修改后的地址是这
            //    个）+CRC 校验（两字节）
            // 正确返回和发送命令相同
            bool result = false;
            try
            {
                byte[] btbuf = new byte[5];
                btbuf[0] = 0x00;
                btbuf[1] = 0x06;
                btbuf[2] = 0x00;
                btbuf[3] = 0x01;
                btbuf[4] = 0x00;
                btbuf[5] = (byte)intNumAddress;
                byte[] crc = ModbusUtility.CalculateCrc(btbuf);
                byte[] btCmd = new byte[7];
                for (int i = 0; i <= 5; i++)
                {
                    btCmd[i] = btbuf[i];
                }
                btCmd[6] = crc[0];
                btCmd[7] = crc[1];
                m_locCOM.DiscardInBuffer();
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
                if (btBuff==btCmd)
                {
                    result = true;
                }
            }
            catch(Exception ex)
            {
                MessageBox.Show("HHC-R4I4D_ModifyModelAddress" + ex.ToString());              
            }

            return result;
            
        }
        /// <summary>
        /// 修改模块通讯速率
        /// </summary>
        /// <param name="intBaudRate">需要设置的通讯速率</param>
        /// <returns></returns>
        public static bool ModifyModelComBaudRate(SerialPort m_locCOM, int intBaudRate)
        {
            bool result = false;
            string strCmd = "";

            try
            {
                switch (intBaudRate)
                {
                    case 1200:
                        strCmd = R4I4D_Rate1200;
                        break;
                    case 2400:
                        strCmd = R4I4D_Rate2400;
                        break;
                    case 4800:
                        strCmd = R4I4D_Rate4800;
                        break;
                    case 9600:
                        strCmd = R4I4D_Rate9600;
                        break;
                    case 19200:
                        strCmd = R4I4D_Rate19200;
                        break;
                }
                byte[] btCmd = DataConvertUtility.HexStringToByte(strCmd);
                m_locCOM.DiscardInBuffer();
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
                    result = true;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("HHC-R4I4D_ModifyModelComBaudRate" + ex.ToString());                
            }
           
            return result;
        }
              

    }

    public struct tpR4I4DXStatus
    {
        public bool bX1;
        public bool bX2;
        public bool bX3;
        public bool bX4;
        public bool bXVal;
    }
}
