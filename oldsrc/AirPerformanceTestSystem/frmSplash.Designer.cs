namespace AirPerformanceTestSystem
{
    partial class frmSplash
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
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(frmSplash));
            this.label1 = new System.Windows.Forms.Label();
            this.btnIEC = new System.Windows.Forms.Button();
            this.btnASTM = new System.Windows.Forms.Button();
            this.label2 = new System.Windows.Forms.Label();
            this.label3 = new System.Windows.Forms.Label();
            this.SuspendLayout();
            // 
            // label1
            // 
            this.label1.AutoSize = true;
            this.label1.Font = new System.Drawing.Font("Microsoft Sans Serif", 26.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.label1.Location = new System.Drawing.Point(135, 23);
            this.label1.Name = "label1";
            this.label1.Size = new System.Drawing.Size(341, 39);
            this.label1.TabIndex = 0;
            this.label1.Text = "吸尘器性能测试系统";
            // 
            // btnIEC
            // 
            this.btnIEC.Font = new System.Drawing.Font("Microsoft Sans Serif", 21.75F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.btnIEC.Location = new System.Drawing.Point(146, 129);
            this.btnIEC.Name = "btnIEC";
            this.btnIEC.Size = new System.Drawing.Size(286, 82);
            this.btnIEC.TabIndex = 1;
            this.btnIEC.Text = "IEC62885-2:2021";
            this.btnIEC.UseVisualStyleBackColor = true;
            this.btnIEC.Click += new System.EventHandler(this.btnIEC_Click);
            // 
            // btnASTM
            // 
            this.btnASTM.Font = new System.Drawing.Font("Microsoft Sans Serif", 21.75F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.btnASTM.Location = new System.Drawing.Point(146, 232);
            this.btnASTM.Name = "btnASTM";
            this.btnASTM.Size = new System.Drawing.Size(286, 82);
            this.btnASTM.TabIndex = 2;
            this.btnASTM.Text = "ASTM F558-24";
            this.btnASTM.UseVisualStyleBackColor = true;
            this.btnASTM.Click += new System.EventHandler(this.btnASTM_Click);
            // 
            // label2
            // 
            this.label2.Font = new System.Drawing.Font("宋体", 14.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.label2.Location = new System.Drawing.Point(114, 311);
            this.label2.Name = "label2";
            this.label2.Size = new System.Drawing.Size(329, 61);
            this.label2.TabIndex = 3;
            this.label2.Text = " 布拉捷精密科技（苏州）有限公司(©CopyRight2018)";
            this.label2.TextAlign = System.Drawing.ContentAlignment.MiddleCenter;
            this.label2.Visible = false;
            // 
            // label3
            // 
            this.label3.AutoSize = true;
            this.label3.Font = new System.Drawing.Font("Microsoft Sans Serif", 26.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.label3.Location = new System.Drawing.Point(70, 74);
            this.label3.Name = "label3";
            this.label3.Size = new System.Drawing.Size(470, 39);
            this.label3.TabIndex = 4;
            this.label3.Text = "AirPerformanceTestSystem";
            // 
            // frmSplash
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 12F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.BackColor = System.Drawing.SystemColors.ActiveCaption;
            this.ClientSize = new System.Drawing.Size(589, 344);
            this.Controls.Add(this.label3);
            this.Controls.Add(this.label2);
            this.Controls.Add(this.btnASTM);
            this.Controls.Add(this.btnIEC);
            this.Controls.Add(this.label1);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedToolWindow;
            this.Icon = ((System.Drawing.Icon)(resources.GetObject("$this.Icon")));
            this.Name = "frmSplash";
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            this.Text = "吸尘器性能测试系统";
            this.Load += new System.EventHandler(this.frmSplash_Load);
            this.ResumeLayout(false);
            this.PerformLayout();

        }

        #endregion

        private System.Windows.Forms.Label label1;
        private System.Windows.Forms.Button btnIEC;
        private System.Windows.Forms.Button btnASTM;
        private System.Windows.Forms.Label label2;
        private System.Windows.Forms.Label label3;
    }
}