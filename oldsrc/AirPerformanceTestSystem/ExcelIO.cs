
using System;
using System.Data;
using System.Data.OleDb;

using MyDB;
using System.Windows.Forms;
using System.IO;



using System.Reflection;

using NPOI.SS.UserModel;
//using NPOI.XSSF.UserModel;
using NPOI.HSSF.UserModel;
using System.Diagnostics; //Process  类使用
using System.Runtime.InteropServices;
using Microsoft.Office.Interop.Excel;  //dll调用时使用



namespace AirPerformanceTestSystem
{
   public class ExcelIO
    {
        private string _ReturnMessage;

       //[STAThread]
        public ExcelIO()
        {

        }
     
      

        public static bool ExportExcel(string RecID,MyDB.Database ref_Db,string strIECorASTM)
        {
            // System.AppDomain.CurrentDomain.BaseDirectory + @"Report\" + string.Format("{0:yyyyMMddHHmmss}", System.DateTime.Now) + ".xls";
            string fileTempletName = System.AppDomain.CurrentDomain.BaseDirectory + @"Report\" +strIECorASTM + @"\"+strIECorASTM+ ".xlsx";
            string fileExportName = System.AppDomain.CurrentDomain.BaseDirectory + @"Report\" + strIECorASTM + @"\" + RecID + ".xlsx"; ;
            string strSql = "select HoleSize,TestVolt,TestCurrent,TestPower,TestH,TestQ,TestP2,TestEta,RoomTemp,RoomHumi from aprecdetail where RecID = '" + RecID + "'";
            //HoleSize,TestVolt,TestCurrent,TestPower,TestH,TestQ,TestP2,TestEta,RoomTemp,RoomHumi
            System.Data.DataTable dt = new System.Data.DataTable();
            if(!ref_Db.ExecuteDataSet(strSql))
            {
                MessageBox.Show("ExportExcel：数据查询失败，没有该记录号"+ RecID);
                return false;
            }
            else
            {
                dt = ref_Db.dataSet.Tables[0];
            }

            if (!System.IO.File.Exists(fileTempletName))
            {
                MessageBox.Show("ExportExcel："+ strIECorASTM +".xlsx 模板已丢失");
                return false;
            }
            else
            {
                if (!System.IO.File.Exists(fileExportName))
                {
                    File.Copy(fileTempletName, fileExportName);
                }
            }

            Microsoft.Office.Interop.Excel.Application xlApp = new Microsoft.Office.Interop.Excel.Application();
            xlApp.Visible = true;  //WIN10里面必须设置为true，否则打开出错
            if (xlApp == null)
            {                
                MessageBox.Show( "无法创建Excel对象，可能您的计算机未安装Excel");
                return false;
            }

            Microsoft.Office.Interop.Excel.Workbook workbook = xlApp.Workbooks.Open(fileExportName, Missing.Value, Missing.Value, Missing.Value, Missing.Value,
Missing.Value, Missing.Value, Missing.Value, Missing.Value,
Missing.Value, Missing.Value, Missing.Value, Missing.Value);

            Microsoft.Office.Interop.Excel.Worksheet worksheet = (Microsoft.Office.Interop.Excel.Worksheet)workbook.Worksheets[1];//取得sheet1
           

            //写入对应孔径数值
            for (int r = 0; r < dt.Rows.Count; r++)
            {
                for (int i = 0; i < 10; i++)  //dt.Columns.Count
                {
                    worksheet.Cells[r + 9, i + 1] = dt.Rows[r][i].ToString();
                }
            }

            //int intIndex

            DateTime dtime = DateTime.ParseExact("dt.Rows[0].ToString()", "yyyyMMddHHmmss", System.Globalization.CultureInfo.CurrentCulture);
            worksheet.Cells[48, 9] = dtime.ToLongDateString();

            return true;
        }
        private static bool IsIEC(double holesize)
        {
            //bool isInteger = Math.Abs(holesize - Math.Truncate(holesize)) < double.Epsilon;
            // 或者用 Math.Floor（正数相同，负数注意）
            bool isInteger2 = holesize == Math.Floor(holesize);
            return isInteger2;
        }

        public static bool ExportExcel(System.Data.DataTable dtHead, System.Data.DataTable dtDetail, string saveFileName)
        {
            #region office
            bool fileSaved = false;
            Microsoft.Office.Interop.Excel.Application xlApp = new Microsoft.Office.Interop.Excel.Application();
            if (xlApp == null)
            {
                MessageBox.Show("无法创建Excel对象，可能您的计算机未安装Excel");
                return false;
            }
            xlApp.Visible = false;
            xlApp.DisplayAlerts = false;
            Microsoft.Office.Interop.Excel.Workbooks workbooks = xlApp.Workbooks;

            Microsoft.Office.Interop.Excel.Workbook workbook = workbooks.Add(saveFileName);  // workbooks.Open(saveFileName); // workbooks.Add(Microsoft.Office.Interop.Excel.XlWBATemplate.xlWBATWorksheet);
            Microsoft.Office.Interop.Excel.Worksheet worksheet = (Microsoft.Office.Interop.Excel.Worksheet)workbook.Worksheets[1];//取得sheet1
            //Microsoft.Office.Interop.Excel.Worksheet worksheet2 = (Microsoft.Office.Interop.Excel.Worksheet)workbook.Worksheets.Add();


            long totalCount = dtHead.Rows.Count;


            // worksheet.Name = "详细信息";
            //写入
            if (IsIEC(Convert.ToDouble( dtDetail.Rows[0][3])))  //是欧标时才判断当前流量单位 20260803修改
            {
                if (dtHead.Rows[0][13].ToString() == "0")  //判断当前流量单位是否为m³/min
                {
                    worksheet.Cells[7, 6] = "Air flow" + Environment.NewLine + "(q,m³/min)";
                    Range range = (Range)worksheet.Cells[7, 6]; // worksheet.Columns[7, 6];
                    range.ColumnWidth = 9.38;
                    range = null;
                    worksheet.Cells[20, 7] = "Max.airflow[m³/min]";//20260908 add
                }
            }

            worksheet.Cells[2, 2] = "'" + dtHead.Rows[0][0].ToString();  //测试编号RecID
            worksheet.Cells[2, 8] = dtHead.Rows[0][1]; //产品名称ProductName
            worksheet.Cells[3, 3] = dtHead.Rows[0][2];  //电机型号MotorModel
            worksheet.Cells[3, 7] = dtHead.Rows[0][3];   //产品型号ProductModel
            worksheet.Cells[4, 3] = dtHead.Rows[0][4];  //ratevoltage
            worksheet.Cells[5, 3] = dtHead.Rows[0][5];  //frequency
            worksheet.Cells[5, 7] = dtHead.Rows[0][6];  //atmosphere
            worksheet.Cells[6, 3] = dtHead.Rows[0][7]; //testtimes
            worksheet.Cells[6, 7] = dtHead.Rows[0][8];   //warmuptime
            worksheet.Cells[6, 10] = dtHead.Rows[0][9];  //open orifice time
                                                         //worksheet.Cells[20, 5] = dtHead.Rows[0][10];  //flowCal
                                                         //worksheet.Cells[20, 9] = dtHead.Rows[0][11];  //P2Cal
                                                         //worksheet.Cells[21, 2] = dtHead.Rows[0][12];  //remark
            if (GlobalPara.g_tpRecHead.BoxID == "B")
            {
                worksheet.Cells[48, 9] = DateTime.ParseExact(dtHead.Rows[0][0].ToString(), "yyyyMMddHHmmss", new System.Globalization.CultureInfo("zh-CN", true)); //字符串直接转日期
                worksheet.Cells[20, 5] = dtHead.Rows[0][10];  //flowCalflows.Max();  //flowCal
                worksheet.Cells[20, 9] = dtHead.Rows[0][11];  //P2Calp2s.Max();  //P2Cal
                worksheet.Cells[21, 2] = dtHead.Rows[0][12];  //remark
            }
            else
            {
                worksheet.Cells[54, 9] = DateTime.ParseExact(dtHead.Rows[0][0].ToString(), "yyyyMMddHHmmss", new System.Globalization.CultureInfo("zh-CN", true)); //字符串直接转日期
                worksheet.Cells[26, 5] = dtHead.Rows[0][10];  //flowCal  flows.Max();  //flowCal
                worksheet.Cells[26, 9] = dtHead.Rows[0][11];  //P2Calp2s.Max();  //P2Cal
                worksheet.Cells[27, 2] = dtHead.Rows[0][12];  //remark
            }

            for (int r = 0; r < dtDetail.Rows.Count; r++)
            {
                for (int i = 2; i < 12; i++)  
                {
                    worksheet.Cells[r + 9, i - 1] = dtDetail.Rows[r][i].ToString();
                }
            }

            if (saveFileName != "")
            {
                try
                {
                    workbook.Saved = true;
                    workbook.SaveCopyAs(saveFileName);

                    fileSaved = true;
                }
                catch (Exception ex)
                {
                    fileSaved = false;
                    MessageBox.Show("导出文件时出错,文件可能正被打开！\n" + ex.Message);
                }
            }
            else
            {
                fileSaved = false;
            }

            #region 释放Excel对应的对象
            xlApp.Visible = false;

            //xlApp.Application.Workbooks.Close();
            //xlApp.Quit();           
            //System.Runtime.InteropServices.Marshal.ReleaseComObject(worksheet);
            //System.Runtime.InteropServices.Marshal.ReleaseComObject(workbook);
            //System.Runtime.InteropServices.Marshal.ReleaseComObject(workbooks);
            //System.Runtime.InteropServices.Marshal.ReleaseComObject(xlApp);
            //worksheet = null;
            //workbook = null;
            //workbooks = null;
            //xlApp = null;
            //GC.Collect();
            //GC.WaitForPendingFinalizers();

            Kill(xlApp);
            #endregion
            return fileSaved;
            #endregion

            #region NPOI   对chart表支持不好，暂时不用
          
            //HSSFWorkbook wookbook = null;
            //using (FileStream fs = File.Open(saveFileName, FileMode.Open,
            //       FileAccess.Read, FileShare.ReadWrite))
            //{
            //    //把xls文件读入workbook变量里，之后就可以关闭了  
            //    wookbook = new HSSFWorkbook(fs);
            //    fs.Close();
            //}
                      
            //ISheet sheet = wookbook.GetSheetAt(0);

            //sheet.GetRow(1).GetCell(1).SetCellValue(dtHead.Rows[0][0].ToString());
            //sheet.GetRow(1).GetCell(7).SetCellValue(dtHead.Rows[0][1].ToString());
            //// worksheet.Cells[2, 8] = dtHead.Rows[0][1]; //report no
            //sheet.GetRow(2).GetCell(2).SetCellValue(dtHead.Rows[0][2].ToString());
            //// worksheet.Cells[3, 3] = dtHead.Rows[0][2];  //model
            //sheet.GetRow(2).GetCell(6).SetCellValue(dtHead.Rows[0][3].ToString());
            //// worksheet.Cells[3, 7] = dtHead.Rows[0][3];   //sample no
            //sheet.GetRow(3).GetCell(2).SetCellValue(dtHead.Rows[0][4].ToString());
            //// worksheet.Cells[4, 3] = dtHead.Rows[0][4];  //ratevoltage
            //sheet.GetRow(4).GetCell(2).SetCellValue(dtHead.Rows[0][5].ToString());
            //// worksheet.Cells[5, 3] = dtHead.Rows[0][5];  //frequency
            //sheet.GetRow(4).GetCell(6).SetCellValue(dtHead.Rows[0][6].ToString());
            //// worksheet.Cells[5, 7] = dtHead.Rows[0][6];  //atmosphere
            //sheet.GetRow(5).GetCell(2).SetCellValue(dtHead.Rows[0][7].ToString());
            //// worksheet.Cells[6, 3] = dtHead.Rows[0][7]; //testtimes
            //sheet.GetRow(5).GetCell(6).SetCellValue(dtHead.Rows[0][8].ToString());
            //// worksheet.Cells[6, 7] = dtHead.Rows[0][8];   //warmuptime
            //sheet.GetRow(5).GetCell(9).SetCellValue(dtHead.Rows[0][9].ToString());
            //// worksheet.Cells[6, 10] = dtHead.Rows[0][9];  //open orifice time
            //sheet.GetRow(19).GetCell(4).SetCellValue(dtHead.Rows[0][10].ToString());
            //// worksheet.Cells[20, 5] = dtHead.Rows[0][10];  //flowCal
            //sheet.GetRow(19).GetCell(8).SetCellValue(dtHead.Rows[0][11].ToString());
            //// worksheet.Cells[20, 9] = dtHead.Rows[0][11];  //P2Cal
            //sheet.GetRow(20).GetCell(1).SetCellValue(dtHead.Rows[0][12].ToString());
            //// worksheet.Cells[21, 2] = dtHead.Rows[0][12];  //remark

            //for (int r = 0; r < dtDetail.Rows.Count; r++)
            //{
            //    for (int c = 0; c < 10; c++)  //最后一行大循环个数不导出
            //    {
            //       // worksheet.Cells[r + 8, c - 1] = "'" + dtDetail.Rows[r][c].ToString();
            //        sheet.GetRow(r+8).GetCell(c).SetCellValue(double.Parse(dtDetail.Rows[r][c+2].ToString()));
            //    }
            //}
            //sheet.ForceFormulaRecalculation = true;  //要求公式重算结果

            //using (FileStream fileStream = File.Create(saveFileName))   //saveFileName
            //{
            //    wookbook.Write(fileStream);
            //    fileStream.Close();
            //}
            //return true;
            #endregion
        }

        [DllImport("User32.dll", CharSet = CharSet.Auto)]
        public static extern int GetWindowThreadProcessId(IntPtr hwnd, out int ID);

       /// <summary>
       /// 根据excel进程ID结束excel进程
       /// </summary>
       /// <param name="excel"></param>
       /// <returns></returns>
        public static bool Kill(Microsoft.Office.Interop.Excel.Application excel)
        {
            try
            {
                IntPtr t = new IntPtr(excel.Hwnd);   //得到Excel的句柄  
                int tag = 0;
                GetWindowThreadProcessId(t, out tag);   //获取本进程id  
                System.Diagnostics.Process p = System.Diagnostics.Process.GetProcessById(tag);   //获取此进程的引用  
                p.Kill();     //关闭进程  
                return true;
            }
            catch 
            {
                return false;
            }
        }
    }
}
