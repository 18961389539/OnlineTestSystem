namespace AirPerformanceTestSystem
{
    partial class frmQuery
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(frmQuery));
            this.dGridVHead = new System.Windows.Forms.DataGridView();
            this.groupBox1 = new System.Windows.Forms.GroupBox();
            this.radioMotorModel = new System.Windows.Forms.RadioButton();
            this.radioRecID = new System.Windows.Forms.RadioButton();
            this.txtMotorModel = new System.Windows.Forms.TextBox();
            this.radioDate = new System.Windows.Forms.RadioButton();
            this.txtRecID = new System.Windows.Forms.TextBox();
            this.btnQuery = new System.Windows.Forms.Button();
            this.dateTimePicker2 = new System.Windows.Forms.DateTimePicker();
            this.label1 = new System.Windows.Forms.Label();
            this.dateTimePicker1 = new System.Windows.Forms.DateTimePicker();
            this.btnImport = new System.Windows.Forms.Button();
            this.btnExit = new System.Windows.Forms.Button();
            this.dGridVDetail = new System.Windows.Forms.DataGridView();
            this.chkCN = new System.Windows.Forms.CheckBox();
            this.chkEN = new System.Windows.Forms.CheckBox();
            this.panel1 = new System.Windows.Forms.Panel();
            ((System.ComponentModel.ISupportInitialize)(this.dGridVHead)).BeginInit();
            this.groupBox1.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.dGridVDetail)).BeginInit();
            this.panel1.SuspendLayout();
            this.SuspendLayout();
            // 
            // dGridVHead
            // 
            this.dGridVHead.AllowUserToAddRows = false;
            this.dGridVHead.AllowUserToDeleteRows = false;
            this.dGridVHead.Anchor = ((System.Windows.Forms.AnchorStyles)(((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left) 
            | System.Windows.Forms.AnchorStyles.Right)));
            this.dGridVHead.AutoSizeColumnsMode = System.Windows.Forms.DataGridViewAutoSizeColumnsMode.AllCells;
            this.dGridVHead.AutoSizeRowsMode = System.Windows.Forms.DataGridViewAutoSizeRowsMode.AllCells;
            this.dGridVHead.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            this.dGridVHead.Location = new System.Drawing.Point(4, 191);
            this.dGridVHead.Name = "dGridVHead";
            this.dGridVHead.RowTemplate.Height = 23;
            this.dGridVHead.Size = new System.Drawing.Size(1476, 169);
            this.dGridVHead.TabIndex = 0;
            this.dGridVHead.DoubleClick += new System.EventHandler(this.dGridVHead_DoubleClick);
            // 
            // groupBox1
            // 
            this.groupBox1.Controls.Add(this.radioMotorModel);
            this.groupBox1.Controls.Add(this.radioRecID);
            this.groupBox1.Controls.Add(this.txtMotorModel);
            this.groupBox1.Controls.Add(this.radioDate);
            this.groupBox1.Controls.Add(this.txtRecID);
            this.groupBox1.Controls.Add(this.btnQuery);
            this.groupBox1.Controls.Add(this.dateTimePicker2);
            this.groupBox1.Controls.Add(this.label1);
            this.groupBox1.Controls.Add(this.dateTimePicker1);
            this.groupBox1.Font = new System.Drawing.Font("宋体", 14.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.groupBox1.Location = new System.Drawing.Point(6, 3);
            this.groupBox1.Name = "groupBox1";
            this.groupBox1.Size = new System.Drawing.Size(860, 157);
            this.groupBox1.TabIndex = 1;
            this.groupBox1.TabStop = false;
            this.groupBox1.Text = "数据查询DataQuery";
            // 
            // radioMotorModel
            // 
            this.radioMotorModel.AutoSize = true;
            this.radioMotorModel.Font = new System.Drawing.Font("宋体", 14.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.radioMotorModel.Location = new System.Drawing.Point(19, 114);
            this.radioMotorModel.Name = "radioMotorModel";
            this.radioMotorModel.Size = new System.Drawing.Size(213, 23);
            this.radioMotorModel.TabIndex = 12;
            this.radioMotorModel.TabStop = true;
            this.radioMotorModel.Text = "电机型号Motor Model";
            this.radioMotorModel.UseVisualStyleBackColor = true;
            // 
            // radioRecID
            // 
            this.radioRecID.AutoSize = true;
            this.radioRecID.Font = new System.Drawing.Font("宋体", 14.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.radioRecID.Location = new System.Drawing.Point(19, 73);
            this.radioRecID.Name = "radioRecID";
            this.radioRecID.Size = new System.Drawing.Size(164, 23);
            this.radioRecID.TabIndex = 12;
            this.radioRecID.TabStop = true;
            this.radioRecID.Text = "检验号Test No.";
            this.radioRecID.UseVisualStyleBackColor = true;
            // 
            // txtMotorModel
            // 
            this.txtMotorModel.Font = new System.Drawing.Font("宋体", 12F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.txtMotorModel.Location = new System.Drawing.Point(292, 111);
            this.txtMotorModel.Name = "txtMotorModel";
            this.txtMotorModel.Size = new System.Drawing.Size(455, 26);
            this.txtMotorModel.TabIndex = 10;
            // 
            // radioDate
            // 
            this.radioDate.AutoSize = true;
            this.radioDate.Font = new System.Drawing.Font("宋体", 14.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.radioDate.Location = new System.Drawing.Point(19, 34);
            this.radioDate.Name = "radioDate";
            this.radioDate.Size = new System.Drawing.Size(183, 23);
            this.radioDate.TabIndex = 11;
            this.radioDate.TabStop = true;
            this.radioDate.Text = "测试日期TestDate";
            this.radioDate.UseVisualStyleBackColor = true;
            // 
            // txtRecID
            // 
            this.txtRecID.Font = new System.Drawing.Font("宋体", 12F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.txtRecID.Location = new System.Drawing.Point(292, 70);
            this.txtRecID.Name = "txtRecID";
            this.txtRecID.Size = new System.Drawing.Size(455, 26);
            this.txtRecID.TabIndex = 10;
            // 
            // btnQuery
            // 
            this.btnQuery.Font = new System.Drawing.Font("宋体", 14.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.btnQuery.Location = new System.Drawing.Point(753, 30);
            this.btnQuery.Name = "btnQuery";
            this.btnQuery.Size = new System.Drawing.Size(85, 66);
            this.btnQuery.TabIndex = 7;
            this.btnQuery.Text = "查询Query";
            this.btnQuery.UseVisualStyleBackColor = true;
            this.btnQuery.Click += new System.EventHandler(this.btnQuery_Click);
            // 
            // dateTimePicker2
            // 
            this.dateTimePicker2.Location = new System.Drawing.Point(562, 33);
            this.dateTimePicker2.Name = "dateTimePicker2";
            this.dateTimePicker2.Size = new System.Drawing.Size(185, 29);
            this.dateTimePicker2.TabIndex = 4;
            // 
            // label1
            // 
            this.label1.AutoSize = true;
            this.label1.Font = new System.Drawing.Font("宋体", 14.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.label1.Location = new System.Drawing.Point(496, 40);
            this.label1.Name = "label1";
            this.label1.Size = new System.Drawing.Size(48, 19);
            this.label1.TabIndex = 3;
            this.label1.Text = "到To";
            // 
            // dateTimePicker1
            // 
            this.dateTimePicker1.Location = new System.Drawing.Point(292, 33);
            this.dateTimePicker1.Name = "dateTimePicker1";
            this.dateTimePicker1.Size = new System.Drawing.Size(185, 29);
            this.dateTimePicker1.TabIndex = 2;
            // 
            // btnImport
            // 
            this.btnImport.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Right)));
            this.btnImport.Font = new System.Drawing.Font("宋体", 14.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.btnImport.Location = new System.Drawing.Point(1130, 33);
            this.btnImport.Name = "btnImport";
            this.btnImport.Size = new System.Drawing.Size(153, 66);
            this.btnImport.TabIndex = 8;
            this.btnImport.Text = "导出到ExportToExcel";
            this.btnImport.UseVisualStyleBackColor = true;
            this.btnImport.Click += new System.EventHandler(this.btnExport_Click);
            // 
            // btnExit
            // 
            this.btnExit.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Right)));
            this.btnExit.Font = new System.Drawing.Font("宋体", 14.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.btnExit.Location = new System.Drawing.Point(1364, 33);
            this.btnExit.Name = "btnExit";
            this.btnExit.Size = new System.Drawing.Size(85, 66);
            this.btnExit.TabIndex = 9;
            this.btnExit.Text = "返回Return";
            this.btnExit.UseVisualStyleBackColor = true;
            this.btnExit.Click += new System.EventHandler(this.btnExit_Click);
            // 
            // dGridVDetail
            // 
            this.dGridVDetail.AllowUserToAddRows = false;
            this.dGridVDetail.AllowUserToDeleteRows = false;
            this.dGridVDetail.Anchor = ((System.Windows.Forms.AnchorStyles)((((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom) 
            | System.Windows.Forms.AnchorStyles.Left) 
            | System.Windows.Forms.AnchorStyles.Right)));
            this.dGridVDetail.AutoSizeColumnsMode = System.Windows.Forms.DataGridViewAutoSizeColumnsMode.AllCells;
            this.dGridVDetail.AutoSizeRowsMode = System.Windows.Forms.DataGridViewAutoSizeRowsMode.AllCells;
            this.dGridVDetail.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            this.dGridVDetail.Location = new System.Drawing.Point(4, 377);
            this.dGridVDetail.Name = "dGridVDetail";
            this.dGridVDetail.RowTemplate.Height = 23;
            this.dGridVDetail.Size = new System.Drawing.Size(1476, 366);
            this.dGridVDetail.TabIndex = 10;
            // 
            // chkCN
            // 
            this.chkCN.AutoSize = true;
            this.chkCN.Checked = true;
            this.chkCN.CheckState = System.Windows.Forms.CheckState.Checked;
            this.chkCN.Font = new System.Drawing.Font("宋体", 14.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.chkCN.Location = new System.Drawing.Point(15, 12);
            this.chkCN.Name = "chkCN";
            this.chkCN.Size = new System.Drawing.Size(104, 23);
            this.chkCN.TabIndex = 11;
            this.chkCN.Text = "中文报告";
            this.chkCN.UseVisualStyleBackColor = true;
            // 
            // chkEN
            // 
            this.chkEN.AutoSize = true;
            this.chkEN.Font = new System.Drawing.Font("宋体", 14.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.chkEN.Location = new System.Drawing.Point(15, 41);
            this.chkEN.Name = "chkEN";
            this.chkEN.Size = new System.Drawing.Size(168, 23);
            this.chkEN.TabIndex = 11;
            this.chkEN.Text = "English Report";
            this.chkEN.UseVisualStyleBackColor = true;
            // 
            // panel1
            // 
            this.panel1.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Right)));
            this.panel1.BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle;
            this.panel1.Controls.Add(this.chkCN);
            this.panel1.Controls.Add(this.chkEN);
            this.panel1.Location = new System.Drawing.Point(906, 24);
            this.panel1.Name = "panel1";
            this.panel1.Size = new System.Drawing.Size(218, 75);
            this.panel1.TabIndex = 12;
            // 
            // frmQuery
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 12F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.BackColor = System.Drawing.SystemColors.ActiveCaption;
            this.ClientSize = new System.Drawing.Size(1482, 750);
            this.Controls.Add(this.panel1);
            this.Controls.Add(this.dGridVDetail);
            this.Controls.Add(this.btnExit);
            this.Controls.Add(this.btnImport);
            this.Controls.Add(this.groupBox1);
            this.Controls.Add(this.dGridVHead);
            this.Icon = ((System.Drawing.Icon)(resources.GetObject("$this.Icon")));
            this.Name = "frmQuery";
            this.Text = "数据查询";
            this.WindowState = System.Windows.Forms.FormWindowState.Maximized;
            this.FormClosing += new System.Windows.Forms.FormClosingEventHandler(this.frmQuery_FormClosing);
            this.Load += new System.EventHandler(this.frmQuery_Load);
            ((System.ComponentModel.ISupportInitialize)(this.dGridVHead)).EndInit();
            this.groupBox1.ResumeLayout(false);
            this.groupBox1.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)(this.dGridVDetail)).EndInit();
            this.panel1.ResumeLayout(false);
            this.panel1.PerformLayout();
            this.ResumeLayout(false);

        }

        #endregion

        private System.Windows.Forms.DataGridView dGridVHead;
        private System.Windows.Forms.GroupBox groupBox1;
        private System.Windows.Forms.Label label1;
        private System.Windows.Forms.DateTimePicker dateTimePicker1;
        private System.Windows.Forms.Button btnQuery;
        private System.Windows.Forms.DateTimePicker dateTimePicker2;
        private System.Windows.Forms.Button btnImport;
        private System.Windows.Forms.Button btnExit;
        private System.Windows.Forms.TextBox txtRecID;
        private System.Windows.Forms.DataGridView dGridVDetail;
        private System.Windows.Forms.RadioButton radioDate;
        private System.Windows.Forms.RadioButton radioRecID;
        private System.Windows.Forms.CheckBox chkCN;
        private System.Windows.Forms.CheckBox chkEN;
        private System.Windows.Forms.RadioButton radioMotorModel;
        private System.Windows.Forms.TextBox txtMotorModel;
        private System.Windows.Forms.Panel panel1;
    }
}