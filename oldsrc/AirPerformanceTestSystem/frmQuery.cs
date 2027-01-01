using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

using MyDB;
using System.Data.SqlClient;

using System.IO;



namespace AirPerformanceTestSystem
{
    public partial class frmQuery : Form
    {
        MyDB.Database ref_db = new MyDB.Database();
        public bool dbIsInit = false; //判断数据库是否正常载入

        private DataTable dtHead = new DataTable();
        private DataTable dtDetail = new DataTable();

        //static public  AxXtremeSkinFramework.AxSkinFramework skinFramework;
        //static string skinFolder = System.AppDomain.CurrentDomain.SetupInformation.ApplicationBase;
        
        public frmQuery( MyDB.Database refdb)
        {
            refdb = ref_db;
            dbIsInit = refdb.InitDB();  //判断数据库是否正常载入

            //skinFramework = new AxXtremeSkinFramework.AxSkinFramework();
            //((System.ComponentModel.ISupportInitialize)(skinFramework)).BeginInit();
            //this.Controls.Add(skinFramework);
            //((System.ComponentModel.ISupportInitialize)(skinFramework)).EndInit();
            //skinFramework.LoadSkin(skinFolder + "Office2010.cjstyles", "");
            //this.BackColor = skinFramework.GetColor(XtremeSkinFramework.XTPColorManagerColor.STDCOLOR_BTNFACE);

            InitializeComponent();
        }

        private void frmQuery_Load(object sender, EventArgs e)
        {
            //判断数据库是否正常载入
            if (dbIsInit == false)
            {
                this.Close();
            }
            if (GlobalPara.g_tpRecHead.RecID != "")
            {
                this.txtRecID.Text = GlobalPara.g_tpRecHead.RecID;
            }
            
            this.dateTimePicker1.Value=this.dateTimePicker1.Value.AddDays(-1);
            QueryCurRecord();

        }
         /// <summary>
         /// 获取当前记录数据
         /// </summary>
        private void QueryCurRecord()
        {
            if(GlobalPara.g_tpRecHead.RecID!="")
            {
                string strSQL = string.Format("select * from aprecHead where RecID='{0}'", GlobalPara.g_tpRecHead.RecID);
                if (!GetDataSet(this.dGridVHead, strSQL))
                {
                    MessageBox.Show("没有数据或者查询失败");
                    return;
                }
                strSQL = string.Format("select * from aprecDetail where RecID='{0}'", GlobalPara.g_tpRecHead.RecID);
                if (!GetDataSet(this.dGridVDetail, strSQL))
                {
                    MessageBox.Show("没有数据或者查询失败");
                }
            }
           
        }

       /// <summary>
       /// 查询所有数据
       /// </summary>
       /// <returns></returns>
        private bool GetDataSet(DataGridView dgv,string strSql)
        {
            //DataSet ds = new DataSet();
                if (ref_db == null) return false;
                if (!ref_db.ExecuteDataSet(strSql))
                {
                    return false;
                }
                if (ref_db.dataSet.Tables.Count <= 0) return false;
                if(dgv==dGridVHead)
                {
                    dtHead = ref_db.dataSet.Tables[0].Copy();
                    dgv.DataSource = dtHead;
                }
                else if(dgv==dGridVDetail)
                {
                    dtDetail = ref_db.dataSet.Tables[0].Copy();
                    dgv.DataSource = dtDetail;
                }
               
                return true;
            
        }

        private void btnQuery_Click(object sender, EventArgs e)
        {
            string strSql = "";

            if (radioRecID.Checked)
            {
                if (txtRecID.Text.Trim() == "")
                {
                    MessageBox.Show("记录ID为空，请填写ID后重新查询");
                    return;
                }
                else
                {
                    strSql = string.Format("select * from aprecHead where RecID='{0}'", txtRecID.Text.Trim());
                    if (!GetDataSet(this.dGridVHead, strSql))
                    {
                        MessageBox.Show("没有数据或者查询失败");
                        return;
                    }
                }
            }
            else if (radioDate.Checked)
            {
                if (dateTimePicker1.Value > dateTimePicker2.Value)
                {
                    MessageBox.Show("日期设置错误，请重新选择日期,使第一个日期小于第二个日期");
                    return;
                }
                else
                {
                    strSql = string.Format("select * from aprecHead where AddDate between '{0}' and  '{1}' order by AddDate desc ", string.Format("{0:yyyy/MM/dd HH:mm:ss}", this.dateTimePicker1.Value), string.Format("{0:yyyy/MM/dd HH:mm:ss}", this.dateTimePicker2.Value));
                    if (!GetDataSet(this.dGridVHead, strSql))
                    {
                        MessageBox.Show("没有数据或者查询失败");
                        return;
                    }
                }
            }
            else if(radioMotorModel.Checked)
            {
                if (txtMotorModel.Text.Trim() == "")
                {
                    MessageBox.Show("电机型号为空，请填电机型号后重新查询");
                    return;
                }
                else
                {
                    strSql = string.Format("select * from aprecHead where MotorModel='{0}'", txtMotorModel.Text.Trim());
                    if (!GetDataSet(this.dGridVHead, strSql))
                    {
                        MessageBox.Show("没有数据或者查询失败");
                        return;
                    }
                }
            }
            else
            {
                MessageBox.Show("请选择查询条件");

            }
        }

        private void btnExport_Click(object sender, EventArgs e)
        {
            btnImport.Enabled = false;
           try
            {
                if (dGridVHead.RowCount == 0 || dGridVDetail.RowCount == 0)
                {
                    MessageBox.Show("上下两张表都有数据时才可导出数据！");
                    btnImport.Enabled = true;
                    return;
                }

                string strIECorASTM = "";
                string fileTempletName = "";
                string fileExportCNName = "";
                string fileExportENName = "";
                string strID = dGridVHead.CurrentRow.Cells["RecID"].Value.ToString().Trim();
                if (chkCN.Checked)
                {
                    if (GlobalPara.g_tpRecHead.BoxID == "B")
                    {
                        strIECorASTM = "IEC_CN.xlsx";
                        fileTempletName = System.AppDomain.CurrentDomain.BaseDirectory + @"Report\IEC\IEC_CN.xlsx";
                        fileExportCNName = System.AppDomain.CurrentDomain.BaseDirectory + @"Report\IEC\" + strID + "_CN.xlsx";
                    }
                    else
                    {
                        strIECorASTM = "ASTM_CN.xlsx";
                        fileTempletName = System.AppDomain.CurrentDomain.BaseDirectory + @"Report\ASTM\ASTM_CN.xlsx";
                        fileExportCNName = System.AppDomain.CurrentDomain.BaseDirectory + @"Report\ASTM\" + strID + "_CN.xlsx";
                    }
                    if (!System.IO.File.Exists(fileTempletName))
                    {
                        MessageBox.Show("ExportExcel：" + strIECorASTM + "模板已丢失");
                        btnImport.Enabled = true;
                        return;
                    }
                    else
                    {
                        if (System.IO.File.Exists(fileExportCNName))
                        {
                            DialogResult drt = MessageBox.Show(null, "已经存在相同的报表是否删除并继续？", "报表重复提示", MessageBoxButtons.YesNo);
                            if (drt == DialogResult.Yes)
                            {
                                File.Delete(fileExportCNName);
                            }
                            else
                            {
                                btnImport.Enabled = true;
                                return;
                            }
                        }
                        File.Copy(fileTempletName, fileExportCNName);
                    }

                    if (ExcelIO.ExportExcel(dtHead, dtDetail, fileExportCNName))
                    {
                        MessageBox.Show("中文版报告导出成功！");
                       // System.Diagnostics.Process.Start(fileExportCNName);  //导出成功，打开excel文件
                    }
                    else
                    {
                        MessageBox.Show("中文版报告导出失败");
                    }
                }
                if (chkEN.Checked)
                {
                    if (GlobalPara.g_tpRecHead.BoxID == "B")
                    {
                        strIECorASTM = "IEC_EN.xlsx";
                        fileTempletName = System.AppDomain.CurrentDomain.BaseDirectory + @"Report\IEC\IEC_EN.xlsx";
                        fileExportENName = System.AppDomain.CurrentDomain.BaseDirectory + @"Report\IEC\" + strID + "_EN.xlsx";
                    }
                    else
                    {
                        strIECorASTM = "ASTM_EN.xlsx";
                        fileTempletName = System.AppDomain.CurrentDomain.BaseDirectory + @"Report\ASTM\ASTM_EN.xlsx";
                        fileExportENName = System.AppDomain.CurrentDomain.BaseDirectory + @"Report\ASTM\" + strID + "_EN.xlsx";
                    }
                    if (!System.IO.File.Exists(fileTempletName))
                    {
                        MessageBox.Show("ExportExcel：" + strIECorASTM + "模板已丢失");
                        btnImport.Enabled = true;
                        return;
                    }
                    else
                    {
                        if (System.IO.File.Exists(fileExportENName))
                        {
                            DialogResult drt = MessageBox.Show(null, "已经存在相同的报表是否删除并继续？", "报表重复提示", MessageBoxButtons.YesNo);
                            if (drt == DialogResult.Yes)
                            {
                                File.Delete(fileExportENName);
                            }
                            else
                            {
                                btnImport.Enabled = true;
                                return;
                            }
                        }
                        File.Copy(fileTempletName, fileExportENName);
                    }

                    if (ExcelIO.ExportExcel(dtHead, dtDetail, fileExportENName))
                    {
                        MessageBox.Show("英文版报告导出成功！");
                        // System.Diagnostics.Process.Start(fileExportENName);  //导出成功，打开excel文件
                    }
                    else
                    {
                        MessageBox.Show("英文版报告导出失败");
                    }
                }

                if (chkCN.Checked) System.Diagnostics.Process.Start(fileExportCNName);  //导出成功，打开excel文件
                if (chkEN.Checked) System.Diagnostics.Process.Start(fileExportENName);  //导出成功，打开excel文件
            }
            catch
            {

            }
            btnImport.Enabled = true;
            
        }

        private void btnExit_Click(object sender, EventArgs e)
        {
            this.Close();
        }

        private void frmQuery_FormClosing(object sender, FormClosingEventArgs e)
        {
            ref_db.Close();
        }

        //protected override void OnVisibleChanged(EventArgs e)
        //{
        //    base.OnVisibleChanged(e);

        //    if (this.Visible)
        //    {
        //        skinFramework.ApplyWindow(this.Handle.ToInt32());               
        //        //skinFramework.EnableThemeDialogTexture(this.btnExit.Handle.ToInt32(), 6);
        //        this.BackColor = skinFramework.GetColor(XtremeSkinFramework.XTPColorManagerColor.STDCOLOR_BTNFACE);
        //    }
        //}

        private void dGridVHead_DoubleClick(object sender, EventArgs e)
        {
            string strID = dGridVHead.CurrentRow.Cells["RecID"].Value.ToString();
            string strSql = string.Format("select * from aprecDetail where RecID='{0}'", strID);
            if (!GetDataSet(this.dGridVDetail, strSql))
            {
                MessageBox.Show("没有数据或者查询失败");
            }
            strSql = string.Format("select * from aprecHead where RecID='{0}'", strID);
            if (!GetDataSet(this.dGridVHead, strSql))
            {
                MessageBox.Show("没有数据或者查询失败");
            }

        }
    }
}
