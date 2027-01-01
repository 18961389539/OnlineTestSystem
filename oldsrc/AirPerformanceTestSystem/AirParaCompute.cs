using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Data;

namespace AirPerformanceTestSystem
{
    /// <summary>
    /// 空气参数计算类
    ///参考标准 GB/T 20291.1-2014/IEC 60312-1:2010 和 IEC60312-1:2013
    /// </summary>
   public  class AirParaCompute
    {
       public static int _OrificePlateThick_IEC=2;  //欧标孔板厚度
        private static double _Dr = 0;  
       public static int OrificePlateThick_IEC
       {
           get { return _OrificePlateThick_IEC; }

           set 
           {
               if (value == OrificePlateThick_IEC)
                   return;
               _OrificePlateThick_IEC = value;
           }
       }

       /// <summary>
       /// 根据箱子型号初始化孔径
       /// </summary>
       /// <param name="sBoxID"></param>
       public static void InitHoles(string sBoxID)  //初始化孔板尺寸
       {
           if (sBoxID=="B")  //欧款孔径
           {
               string[] strholesize = GlobalPara.HolesCFG.HolesB.Split(',');
                int num = strholesize.Length;
                double[] dholesize = new double[num];
                for(int i=1;i<num;i++)
                {
                    dholesize[i] = double.Parse(strholesize[i]);
                }
                dholesize=dholesize.OrderByDescending(x => x).ToArray();
                string[] strhk = GlobalPara.HolesCFG.HKB.Split(',');
                GlobalPara.g_tpHole = new tpHole[num];
               for (int i = 1; i < num; i++) {
                   GlobalPara.g_tpHole[i].HoleSize = dholesize[i-1];
                    GlobalPara.g_tpHole[i].HoleHK = double.Parse(strhk[i]);
                   GlobalPara.g_tpRecDetail[i].HoleSize = dholesize[i - 1]; 
               }               
           }          
           else if (sBoxID == "A")
           {
                string[] strholesize = GlobalPara.HolesCFG.HolesA.Split(',');
                int num = strholesize.Length;
                double[] dholesize = new double[num];
                for (int i = 1; i < num; i++)
                {
                    dholesize[i] = double.Parse(strholesize[i]);
                }
                dholesize = dholesize.OrderByDescending(x => x).ToArray();
                string[] strhk = GlobalPara.HolesCFG.HKA.Split(',');
                GlobalPara.g_tpHole = new tpHole[num];
                for (int i = 1; i < num; i++)
                {
                    GlobalPara.g_tpHole[i].HoleSize = dholesize[i - 1];
                    GlobalPara.g_tpHole[i].HoleHK = double.Parse(strhk[i]);
                    GlobalPara.g_tpRecDetail[i].HoleSize = dholesize[i - 1];
                }
            }

       }

       #region 欧标计算
       /// <summary>
       /// 修正负压值,单位千帕kPa 
       /// </summary>
       /// <param name="nHoleid">孔径ID</param>
       private static void CorrectH_IEC(int nHoleid)
       {
           if(GlobalPara.g_tpRecDetail[nHoleid].TestCurrent==0)
           {
               GlobalPara.g_tpRecDetail[nHoleid].CorrectH = 0;
               GlobalPara.g_tpRecDetail[nHoleid].P_RH = 0;
               GlobalPara.g_tpRecDetail[nHoleid].Dm = 0;
               GlobalPara.g_tpRecDetail[nHoleid].VrvVm = 0;
               return;
           }
           GlobalPara.g_tpRecDetail[nHoleid].TestH=GlobalPara.g_tpHole[nHoleid].HoleHK * GlobalPara.g_tpRecDetail[nHoleid].TestH;  //真空度系数修正

           double RH = GlobalPara.g_tpRecDetail[nHoleid].RoomHumi;
           double Td = GlobalPara.g_tpRecDetail[nHoleid].RoomTemp;
           double Tw = (-5.806 + 0.672 * Td - 0.006 * Td * Td + (0.061 + 0.004 * Td + 0.000099 * Td * Td) * GlobalPara.g_tpRecDetail[nHoleid].RoomHumi + (-0.000033 - 0.000005 * Td - 0.0000001 * Td * Td) * GlobalPara.g_tpRecDetail[nHoleid].RoomHumi * GlobalPara.g_tpRecDetail[nHoleid].RoomHumi);
           
           GlobalPara.g_tpRecDetail[nHoleid].P_RH = 0.001*(0.44-RH*(2.32+0.212*Td+0.00028*Math.Pow(Td,3))); 
           
           GlobalPara.g_tpRecDetail[nHoleid].Dm = (GlobalPara.g_tpRecDetail[nHoleid].RoomPress+GlobalPara.g_tpRecDetail[nHoleid].P_RH) / 101.3 * 293 / (273 + GlobalPara.g_tpRecDetail[nHoleid].RoomTemp);

           GlobalPara.g_tpRecDetail[nHoleid].VrvVm = GlobalPara.g_tpProgram.VoltSpec / GlobalPara.g_tpRecDetail[nHoleid].TestVolt;

           double f = Math.Pow(GlobalPara.g_tpRecDetail[nHoleid].Dm, -0.67) * Math.Pow(GlobalPara.g_tpRecDetail[nHoleid].VrvVm, 1.33);
           GlobalPara.g_tpRecDetail[nHoleid].CorrectH =GlobalPara.g_tpRecDetail[nHoleid].TestH * f;
        
           GlobalPara.g_tpRecDetail[nHoleid].RoomTw = Tw;
       }

       /// <summary>
       /// 修正输入功率，调用此函数之前先调用CorrectH_IEC求得Dm,VrvVm
       /// </summary>
       /// <param name="nHoleid"></param>
       private static void CorrectP1_IEC(int nHoleid)
       {
           if (GlobalPara.g_tpRecDetail[nHoleid].TestCurrent == 0)
           {
               GlobalPara.g_tpRecDetail[nHoleid].CorrectTestPower = GlobalPara.g_tpRecDetail[nHoleid].TestPower;
               GlobalPara.g_tpRecDetail[nHoleid].VoltageOffset = GlobalPara.g_tpZW3414DVals.Volt - GlobalPara.g_tpProgram.VoltSpec;
               return;
           }

           double f = Math.Pow(GlobalPara.g_tpRecDetail[nHoleid].Dm, -0.5) * Math.Pow(GlobalPara.g_tpRecDetail[nHoleid].VrvVm, 2);

           GlobalPara.g_tpRecDetail[nHoleid].CorrectTestPower = GlobalPara.g_tpRecDetail[nHoleid].TestPower * f;
           GlobalPara.g_tpRecDetail[nHoleid].VoltageOffset = GlobalPara.g_tpZW3414DVals.Volt - GlobalPara.g_tpProgram.VoltSpec;
       }
       /// <summary>
       /// 计算流量；负压值必须先经过修正才可以使用
       /// </summary>
       /// <param name="nHoleid"></param>
       private static void ComputeQ_IEC(int nHoleid)
       {
           if (GlobalPara.g_tpRecDetail[nHoleid].TestCurrent == 0)
           {
               GlobalPara.g_tpRecDetail[nHoleid].TestQ = 0;
               return;
           }

           double Alfa = 0.0f;
           if(GlobalPara.g_tpHole[nHoleid].HoleSize<=0.1)
           {
               GlobalPara.g_tpRecDetail[nHoleid].TestQ = 0;
           }
           else
           {
               Alfa=0.595 + 0.0776 * OrificePlateThick_IEC / GlobalPara.g_tpHole[nHoleid].HoleSize - 0.0017 * GlobalPara.g_tpRecDetail[nHoleid].CorrectH;
                double f = Math.Pow(GlobalPara.g_tpRecDetail[nHoleid].Dm, 0.17) * Math.Pow(GlobalPara.g_tpRecDetail[nHoleid].VrvVm, 0.67);
                GlobalPara.g_tpRecDetail[nHoleid].TestQ = Alfa * 0.032 * GlobalPara.g_tpHole[nHoleid].HoleSize * GlobalPara.g_tpHole[nHoleid].HoleSize * Math.Sqrt(GlobalPara.g_tpRecDetail[nHoleid].CorrectH) * f;
            }
       }
       /// <summary>
       /// 计算P2，使用修正过的Q和H
       /// </summary>
       /// <param name="nHoleid"></param>
       private static void ComputeP2_IEC(int nHoleid)
       {
           if (GlobalPara.g_tpRecDetail[nHoleid].TestCurrent == 0)
           {
               GlobalPara.g_tpRecDetail[nHoleid].TestP2=0;
               return;
           }

           GlobalPara.g_tpRecDetail[nHoleid].TestP2 = GlobalPara.g_tpRecDetail[nHoleid].CorrectH * GlobalPara.g_tpRecDetail[nHoleid].TestQ;
       }
       /// <summary>
       /// 计算效率Eta
       /// </summary>
       /// <param name="nHoleid"></param>
       private static void ComputeEta(int nHoleid)
       {
           if (GlobalPara.g_tpRecDetail[nHoleid].TestCurrent == 0)
           {
               GlobalPara.g_tpRecDetail[nHoleid].TestEta = 0;
               return;
           }
           if(GlobalPara.g_tpRecDetail[nHoleid].TestPower<=0)
           {
               GlobalPara.g_tpRecDetail[nHoleid].TestEta = 0;
               return;
           }
           GlobalPara.g_tpRecDetail[nHoleid].TestEta = GlobalPara.g_tpRecDetail[nHoleid].TestP2 / GlobalPara.g_tpRecDetail[nHoleid].TestPower * 100;
       }

       /// <summary>
       /// 欧标计算
       /// </summary>
       /// <param name="nHoleid"></param>
       public static void ComputeIEC(int nHoleid)
       {         
           CorrectH_IEC(nHoleid);
           CorrectP1_IEC(nHoleid);
           ComputeQ_IEC(nHoleid);
           ComputeP2_IEC(nHoleid);
           ComputeEta(nHoleid);
       }
       #endregion

       #region 美标计算

       public static void ComputeASTM(int nHoleid)
       {
           CorrectH_ASTM(nHoleid);
           ComputeQ_ASTM(nHoleid);
           ComputeP2_ASTM(nHoleid);
           ComputeEta(nHoleid);
           CorrectP1_ASTM(nHoleid);
        }


       /// <summary>
       /// 修正负压值，根据空气密度的不同，进行修正；
       /// </summary>
       /// <param name="nHoleid"></param>
       private static void CorrectH_ASTM(int nHoleid)
       {
           double Bt = 0.0f;
           double Tw = 0.0f;
           double Td = 0.0f;
           double dUp = 0.0f;
           double dDown = 0.0f;
           double Dr = 0.0f;
           double Cs = 0.0f;

           Bt = GlobalPara.g_tpRecDetail[nHoleid].RoomPress / 3.3864;
           Td = GlobalPara.g_tpRecDetail[nHoleid].RoomTemp;
           Tw = (-5.806 + 0.672 * Td - 0.006 * Td * Td + (0.061 + 0.004 * Td + 0.000099 * Td * Td) * GlobalPara.g_tpRecDetail[nHoleid].RoomHumi + (-0.000033 - 0.000005 * Td - 0.0000001 * Td * Td) * Math.Sqrt(GlobalPara.g_tpRecDetail[nHoleid].RoomHumi));
    
            Td = Td * 9 / 5 + 32;
            Tw = Tw * 9 / 5 + 32;
   
            dUp = 17.68 * Bt - 0.001978 * Tw * Tw + 0.1064 * Tw + 0.0024575 * Bt * (Td - Tw) - 2.741;
            dDown = Td + 459.7;
    
            Dr = dUp / dDown;
            _Dr = Dr;
            Cs = 1 + 0.667 * (1 - Dr);
            GlobalPara.g_tpRecDetail[nHoleid].TestH = GlobalPara.g_tpHole[nHoleid].HoleHK * GlobalPara.g_tpRecDetail[nHoleid].TestH * 4.018622;                        // inch of water.=kp*4.018622
            GlobalPara.g_tpRecDetail[nHoleid].CorrectH = GlobalPara.g_tpRecDetail[nHoleid].TestH * Cs;

            GlobalPara.g_tpRecDetail[nHoleid].RoomTemp = Td;
            GlobalPara.g_tpRecDetail[nHoleid].RoomPress = Bt;
            GlobalPara.g_tpRecDetail[nHoleid].RoomTw = Tw;
       }
       /// <summary>
       /// 修正输入功率，从功率表上量出来的数据，再经过如下修增即可；
       /// </summary>
       /// <param name="nHoleid"></param>
       /// <param name="Dr"></param>
       private static  void CorrectP1_ASTM(int nHoleid)
       {
           double Cp = 0.0f;
           Cp = 1 + 0.5 * (1 - _Dr);
           GlobalPara.g_tpRecDetail[nHoleid].CorrectTestPower = GlobalPara.g_tpRecDetail[nHoleid].TestPower * Cp;
       }
       /// <summary>
       /// 此为完整的16个孔的，少于这个孔的重写
       /// </summary>
       /// <param name="nHoleid"></param>
       private static void ComputeQ_ASTM(int nHoleid)
       {
           double K1 = 0.0f;
           double Bt = 0.0f;
           Bt = GlobalPara.g_tpRecDetail[nHoleid].RoomPress;
           //K1值计算使用未修正的H; inch of water.
           switch (nHoleid)
           {
               case 1:   //2.5
                   K1 = (0.020416 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.011907 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.019648 * Bt);
                   break;
               case 2:   //2.25
                   K1 = (0.020592 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.008301 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.013704 * Bt);
                   break;
               case 3: //2.0
                   K1 = (0.020765 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004715 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.0077118 * Bt);
                   break;
               case 4:  //1.75
                   K1 = (0.020542 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.007073 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.011543 * Bt);
                   break;
               case 5: //1.5
                   K1 = (0.020628 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004961 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.008104 * Bt);
                   break;
               case 6:   //1.375
                   K1 = (0.020488 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.007172 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.011543 * Bt);
                   break;
               case 7:  //1.25
                   K1 = (0.020621 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004764 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.007466 * Bt);
                   break;
               case 8:  //1.125
                   K1 = (0.02047 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.007073 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.011052 * Bt);
                   break;
               case 9:  //1.0
                   K1 = (0.020513 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004813 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.00717152 * Bt);
                   break;
               case 10:  //0.875
                   K1 = (0.020704 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004961 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.0077609 * Bt);
                   break;
               case 11:   //0.75
                   K1 = (0.020614 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004519 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.006778 * Bt);
                   break;
               case 12:  //0.625
                   K1 = (0.020531 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.003684 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.005108 * Bt);
                   break;
               case 13:  //0.5
                   K1 = (0.0205382 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004519 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.00678 * Bt);
                   break;
               case 14:  //0.375
                   K1 = (0.020029 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.009873 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.012918 * Bt);
                   break;
               case 15:  //0.25
                   K1 = (0.020109 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.018665 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.022988 * Bt);
                   break;
               default:
                   break;
           }

           if (GlobalPara.g_tpRecDetail[nHoleid].HoleSize < 0.1)
           {
               GlobalPara.g_tpRecDetail[nHoleid].TestQ = 0;
           }
           else
           {
               GlobalPara.g_tpRecDetail[nHoleid].TestQ = 21.844*Math.Pow(GlobalPara.g_tpRecDetail[nHoleid].HoleSize,2)*K1*Math.Sqrt(GlobalPara.g_tpRecDetail[nHoleid].CorrectH);  //H:inch of water
           }
           
       }
       /// <summary>
       /// 客户定制10个孔的
       /// </summary>
       /// <param name="nHoleid"></param>
       private static void ComputeQ_ASTM_10(int nHoleid)
       {
           double K1 = 0.0f;
           double Bt = 0.0f;
           Bt = GlobalPara.g_tpRecDetail[nHoleid].RoomPress;
           //K1值计算使用未修正的H; inch of water.
           switch (nHoleid)
           {              
               case 1: //2.0
                   K1 = (0.020765 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004715 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.0077118 * Bt);
                   break;              
               case 2: //1.5
                   K1 = (0.020628 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004961 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.008104 * Bt);
                   break;               
               case 3:  //1.25
                   K1 = (0.020621 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004764 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.007466 * Bt);
                   break;            
               case 4:  //0.875
                   K1 = (0.020704 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004961 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.0077609 * Bt);
                   break;
               case 5:   //0.75
                   K1 = (0.020614 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004519 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.006778 * Bt);
                   break;
               case 6:  //0.625
                   K1 = (0.020531 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.003684 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.005108 * Bt);
                   break;
               case 7:  //0.5
                   K1 = (0.0205382 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.004519 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.00678 * Bt);
                   break;
               case 8:  //0.375
                   K1 = (0.020029 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.009873 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.012918 * Bt);
                   break;
               case 9:  //0.25
                   K1 = (0.020109 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.018665 * Bt) / (0.03607 * GlobalPara.g_tpRecDetail[nHoleid].TestH + 0.022988 * Bt);
                   break;
               default:
                   break;
           }

           if (GlobalPara.g_tpRecDetail[nHoleid].HoleSize < 0.1)
           {
               GlobalPara.g_tpRecDetail[nHoleid].TestQ = 0;
           }
           else
           {
               GlobalPara.g_tpRecDetail[nHoleid].TestQ = 21.844 * Math.Pow(GlobalPara.g_tpRecDetail[nHoleid].HoleSize, 2) * K1 * Math.Sqrt(GlobalPara.g_tpRecDetail[nHoleid].CorrectH);  //H:inch of water
           }

       }

       private static void ComputeP2_ASTM(int nHoleid)
       {
           GlobalPara.g_tpRecDetail[nHoleid].TestP2 = 0.117354 * GlobalPara.g_tpRecDetail[nHoleid].TestQ * GlobalPara.g_tpRecDetail[nHoleid].CorrectH;
       }

        #endregion

        #region 最大值计算
        /// <summary>
        /// 直接计算历史记录中的最大值20260908add
        /// </summary>
        /// <param name="ref_db"></param>
        /// <param name="strRecID"></param>
        /// <returns></returns>
        public static bool ComputeRecordMaxValues(MyDB.Database ref_db, string strRecID)
        {
            string strSql = "";
            if (GlobalPara.g_tpRecDetail[1].TestCurrent == 0)
            {
                return true;
            }
            try
            {
                strSql = "select holesize, TestQ, TestP2 from APrecdetail where recid='" + strRecID + "' order by holesize desc ";
                if (!ref_db.ExecuteDataSet(strSql))
                {
                    MessageBox.Show("ComputeRecordMaxValues-计算最大吸入功率:No data found, please retry again");
                    return false;
                }
                DataTable dt = ref_db.dataSet.Tables[0];
                object obj = dt.Compute($"MAX([TestQ])", "");
                if (obj != DBNull.Value)
                {
                    double max = Convert.ToDouble(obj);
                    strSql = "Update APRechead set MaxP2Cal=" + max.ToString("0.0") + "  where recid='" + strRecID + "'";
                    if (ref_db.ExecuteNonQuery(strSql) == -1)
                    {
                        MessageBox.Show("ComputeRecordMaxValues-计算最大吸入功率:Update fail, please retry again.");
                        return false;
                    }
                }
                obj = dt.Compute($"MAX([TestP2])", "");
                if (obj != DBNull.Value)
                {
                    double max = Convert.ToDouble(obj);
                    strSql = "Update APRechead set MaxFlowCal=" + max.ToString("0.0") + "  where recid='" + strRecID + "'";
                    if (ref_db.ExecuteNonQuery(strSql) == -1)
                    {
                        MessageBox.Show("ComputeRecordMaxValues-计算最大流量:Update fail, please retry again.");
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.ToString());
            }
            return false;
        }
        public static bool ComputeMaxValues(MyDB.Database ref_db, string strRecID)
       {
           string strSql = "";
           if(GlobalPara.g_tpRecDetail[1].TestCurrent==0)
           {
               return true;
           }

            try
            {
                string sqlText = "select holesize, testQ, TestP2 from APrecdetail where recid='" + strRecID + "' order by holesize desc ";
                bool flag2 = !ref_db.ExecuteDataSet(sqlText);
                if (flag2)
                {
                    MessageBox.Show("ComputeMaxValues-最小二乘法计算最大吸入功率:No data found, please retry again");
                    return false;
                }
                else
                {
                    int count = ref_db.dataSet.Tables[0].Rows.Count;
                    double[] array = new double[count+1];
                    double[] array2 = new double[count+1];
                    double[] array3 = new double[count+1];
                    double[] array4 = new double[count+1];
                    double num = 0.0;

                    for (int i = 0; i < count; i++)
                    {
                        array[i + 1] = double.Parse(ref_db.dataSet.Tables[0].Rows[i]["TestQ"].ToString());
                        array2[i + 1] = double.Parse(ref_db.dataSet.Tables[0].Rows[i]["TestP2"].ToString());
                    }
                    double num2 = 0.0;
                    int num3 = 0;
                    for (int j = 1; j < count; j++)
                    {
                        bool flag3 = num2 < array2[j];
                        if (flag3)
                        {
                            num2 = array2[j];
                            num3 = j;
                        }
                    }
                    double num4 = num2;
                    bool flag4 = num3 < 3;
                    if (flag4)
                    {
                        num3 = 1;
                    }
                    else
                    {
                        num3 -= 2;
                    }
                    for (int k = num3; k < count; k++)
                    {
                        array4[k - num3 + 1] = array[k];
                        array3[k - num3 + 1] = array2[k];
                    }
                    num2 = AirParaCompute.CalculateCurveMax(array4, array3, count - 1, ref num);
                    bool flag5 = num2 <= num4 || double.IsNaN(num2) || double.IsInfinity(num2);
                    if (flag5)
                    {
                        num2 = num4;
                    }
                    if (num2 > num4 * 1.1)
                    {
                        num2 = num4;
                    }
                    sqlText = string.Concat(new string[]
                    {
                            "Update APRechead set MaxP2Cal=",
                            num2.ToString(),
                            "  where recid='",
                            strRecID,
                            "'"
                    });
                    bool flag6 = ref_db.ExecuteNonQuery(sqlText) == -1;
                    if (flag6)
                    {
                        MessageBox.Show("ComputeMaxValues-最小二乘法计算最大吸入功率:Update fail, please retry again.");
                        return false;
                    }
                    else
                    {
                        return AirParaCompute.GetMaxAirFlowByCurve(ref_db, strRecID);
                    }

                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.ToString());
                return false;
            }


       }

       /// <summary>
       /// 流量的最大值，通过二次曲线拟合获取
       /// </summary>
       /// <param name="strRecID"></param>
       /// <returns></returns>
       public static bool GetMaxAirFlowByCurve(MyDB.Database ref_db, string strRecID)
       {
           string strSql = "";
           strSql = "select holesize, testQ, TestEta from APrecdetail where recid='" + strRecID + "' order by holesize desc ";
           if (!ref_db.ExecuteDataSet(strSql))
           {
               MessageBox.Show("GetMaxAirFlowByCurve-最小二乘法计算最大流量:No data found, please retry again");
               return false;
           }
           
           double dXzero = 0.0;
           //double dxMax_2 = 0.0;
           int nIndex_2 = 0;
           int nHoleCount = ref_db.dataSet.Tables[0].Rows.Count;
            double[] dX_2 = new double[nHoleCount+1];
            double[] dY_2 = new double[nHoleCount + 1];
            double[] dEta_2 = new double[nHoleCount + 1];
            double[] dQ_2 = new double[nHoleCount + 1];

            for (nIndex_2 = 0; nIndex_2 < nHoleCount; nIndex_2++)
           {
               dX_2[nIndex_2 + 1] = double.Parse(ref_db.dataSet.Tables[0].Rows[nIndex_2]["TestQ"].ToString());
               dY_2[nIndex_2 + 1] = double.Parse(ref_db.dataSet.Tables[0].Rows[nIndex_2]["TestEta"].ToString());
           }

           double dMax_2 = 0.0;
           int nPos_2 = 0;
           double dMasEta = 0.0;
           for (nIndex_2 = 1; nIndex_2 <= nHoleCount; nIndex_2++)
           {
               /*20200606 Old Version
               if (dMax_2 < dY_2[nIndex_2])
               {
                   dMax_2 = dY_2[nIndex_2];
                   nPos_2 = nIndex_2;
               }
                * */
               // TaoV Add It
               if (dMax_2 < dX_2[nIndex_2])
               {
                   dMax_2 = dX_2[nIndex_2];
                   nPos_2 = nIndex_2;
               }
           }
           dMasEta = dMax_2;
           if (nPos_2 >nHoleCount-4)
           {

                strSql = "Update APRechead set MaxFlowCal=" + dMasEta.ToString() + "  where recid='" + strRecID + "'";
                if (ref_db.ExecuteNonQuery(strSql) == -1)
                {
                    MessageBox.Show("GetMaxAirFlowByCurve-最小二乘法计算最大流量:Update fail, please retry again.");
                    return false;
                }
                return true;
           }
          
           for (int i = nPos_2; i <= nHoleCount; i++)
           {
               dQ_2[i - nPos_2 + 1] = dX_2[i];
               dEta_2[i - nPos_2 + 1] = dY_2[i];
           }
           
           dXzero = CalculateZeroCrossX(dQ_2, dEta_2, nHoleCount-1);

           // >>>> TaoV Add
           if (dXzero <= dMax_2 || Double.IsNaN(dXzero) || Double.IsInfinity(dXzero))
           {
               dXzero = dMax_2;
           }
           if(dXzero>(dMax_2*1.1))
            {
                dXzero = dMax_2;
            }
           // <<<<
           strSql = "Update APRechead set MaxFlowCal=" + dXzero.ToString("0.0") + "  where recid='" + strRecID + "'";
           if (ref_db.ExecuteNonQuery(strSql) == -1)
           {
               MessageBox.Show("GetMaxAirFlowByCurve-最小二乘法计算最大流量:Update fail, please retry again.");
               return false;
           }
           return true;
       }

       /// <summary>
       /// dX()是传入的N个X点的参数；dY()是传入的N个Y的参数；Point(dX(n),dY(n))就是一个坐标点；
       ///'dXm:传导出最大值时的X的坐标值；
       ///'返回值：dYmax;
       /// </summary>
       /// <param name="dX">传入的N个X点的参数</param>
       /// <param name="dY">传入的N个Y的参数</param>
       /// <param name="n">Point(dX(n),dY(n))就是一个坐标点</param>
       /// <param name="dXm">传导出最大值时的X的坐标值</param>
       /// <returns></returns>
       public static double CalculateCurveMax(double[] dX, double[] dY, int n, ref double dXm)
       {
           double sXi=0.0;
           double sYi = 0.0;
           double sXi2 = 0.0;
           double sXiYi = 0.0;
           double sXi3 = 0.0;
           double sXi2Yi = 0.0;
           double sXi4 = 0.0;

           for(int nIndex=1;nIndex<=n;nIndex++)
           {
                sXi = sXi + dX[nIndex];
                sYi = sYi + dY[nIndex];
                sXi2 = sXi2 + dX[nIndex] * dX[nIndex];
                sXiYi = sXiYi + dX[nIndex] * dY[nIndex];
                sXi3 = sXi3 + dX[nIndex] * dX[nIndex] * dX[nIndex];
                sXi2Yi = sXi2Yi + dX[nIndex] * dX[nIndex] * dY[nIndex];
                sXi4 = sXi4 + dX[nIndex] * dX[nIndex] * dX[nIndex] * dX[nIndex];
           }

           double K0 =n, K1 = sXi, K2 = sXi2, K3 = sXi3, K4 = sXi4;
           double dL = sYi, dM = sXiYi, dN = sXi2Yi;

           double A3 = ((dN * K1 - dM * K2) * (K2 * K0 - K1 * K1) - (dM * K0 - dL * K1) * (K3 * K1 - K2 * K2)) / ((K4 * K1 - K3 * K2) * (K2 * K0 - K1 * K1) - (K3 * K0 - K2 * K1) * (K3 * K1 - K2 * K2));
           double A2 = ((dM * K0 - dL * K1) - A3 * (K3 * K0 - K2 * K1)) / (K2 * K0 - K1 * K1);
           double A1 = (dL - K1 * A2 - K2 * A3) / K0;

           double Xm = -1 * A2 / (2 * A3);
           double Ym = A1 + A2 * Xm + A3 *Xm*Xm;

           dXm = Xm;

           return Ym;
       }

       /// <summary>
       /// dX()是传入的N个X点的参数；dY()是传入的N个Y的参数；Point(dX(n),dY(n))就是一个坐标点；
       ///'dXm:传导出最大值时的X的坐标值；
       ///'返回值：dYmax;
       /// </summary>
       /// <param name="dX">传入的N个X点的参数</param>
       /// <param name="dY">传入的N个Y的参数</param>
       /// <param name="n">Point(dX(n),dY(n))就是一个坐标点</param>
       /// <returns></returns>
       private static double CalculateZeroCrossX(double[] dX, double[] dY, int n)
       {
           double sXi = 0.0;
           double sYi = 0.0;
           double sXi2 = 0.0;
           double sXiYi = 0.0;
           double sXi3 = 0.0;
           double sXi2Yi = 0.0;
           double sXi4 = 0.0;

           for (int nIndex = 1; nIndex <= n; nIndex++)
           {
               sXi = sXi + dX[nIndex];
               sYi = sYi + dY[nIndex];
               sXi2 = sXi2 + dX[nIndex] * dX[nIndex];
               sXiYi = sXiYi + dX[nIndex] * dY[nIndex];
               sXi3 = sXi3 + dX[nIndex] * dX[nIndex] * dX[nIndex];
               sXi2Yi = sXi2Yi + dX[nIndex] * dX[nIndex] * dY[nIndex];
               sXi4 = sXi4 + dX[nIndex] * dX[nIndex] * dX[nIndex] * dX[nIndex];
           }

           double K0 = n, K1 = sXi, K2 = sXi2, K3 = sXi3, K4 = sXi4;
           double dL = sYi, dM = sXiYi, dN = sXi2Yi;

           double A3 = ((dN * K1 - dM * K2) * (K2 * K0 - K1 * K1) - (dM * K0 - dL * K1) * (K3 * K1 - K2 * K2)) / ((K4 * K1 - K3 * K2) * (K2 * K0 - K1 * K1) - (K3 * K0 - K2 * K1) * (K3 * K1 - K2 * K2));
           double A2 = ((dM * K0 - dL * K1) - A3 * (K3 * K0 - K2 * K1)) / (K2 * K0 - K1 * K1);
           double A1 = (dL - K1 * A2 - K2 * A3) / K0;

           double Xz1 = (-A2 + Math.Sqrt(A2 * A2 - 4 * A3 * A1)) / (2 * A3);
           double Xz2 = (-A2 - Math.Sqrt(A2 * A2 - 4 * A3 * A1)) / (2 * A3);
           if(Xz1>Xz2)
           {
               return Xz1;
           }
           else
           {
               return Xz2;
           }

       }
        #endregion
    }
}
