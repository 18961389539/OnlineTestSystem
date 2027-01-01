using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using AirPerformanceTestSystem;
using csMCC1410;

namespace MCC1410B
{
    public partial class Form1 : Form
    {
        const int XCH = 0;
        const int YCH = 1;
        const int ZCH = 2;
        const int UCH = 3;

        bool[] axis_arry = new bool[4];

        int x_dir = 1;
        int y_dir = 1;
        int z_dir = 1;
        int u_dir = 1;
        int motion_way = 0;

        public Form1()
        {
            InitializeComponent();
            //int nCard = 0;
            //nCard = MCC1410.YK_board_init();//板卡初始化
            //if(nCard <= 0)
            //{
            //    MessageBox.Show("没有找到控制卡","警告");
            //}
            //else 
            //{
            //    String str_num = Convert.ToString(nCard);
            //    String str_info = "系统检测到" + str_num + "张控制MCC1410";
            //    MessageBox.Show(str_info,"提示");
            //    //返回控制张数
            //}

            AxisEnX.Checked = true;
            //AxisEnY.Checked = true;
            //AxisEnZ.Checked = true;
            //AxisEnU.Checked = true;
            AxisOutPlusAndDir.Checked = true;
            OutPutLogicUpEn.Checked = true;
            SdEn.Checked = true;
            PosMove.Checked = true;
            SpeedSetTcuve.Checked = true;

            PosMove.Checked = true;
            motion_way = 1;

            timer1.Enabled = true;
            UpdateControl();
            BeginSpeed.Text = GlobalPara.g_MCC1410Para.BeginSpeed.ToString();
            DrvSpeed.Text = GlobalPara.g_MCC1410Para.DrvSpeed.ToString();
            AccTime.Text = GlobalPara.g_MCC1410Para.AccTime.ToString("0.0");
        }
       

        //定时器
        private void timer1_Tick(object sender, EventArgs e)
        {
             int x_curr_pos = 0,y_curr_pos = 0,z_curr_pos = 0,u_curr_pos = 0;
             int x_crrr_speed = 0, y_curr_speed = 0, z_curr_speed = 0, u_curr_speed = 0;
             //get current pos;
             x_curr_pos = MCC1410.YK_get_command_pos(XCH);
             GetXpos.Text = Convert.ToString(x_curr_pos);

             y_curr_pos = MCC1410.YK_get_command_pos(YCH);
             GetYpos.Text = Convert.ToString(y_curr_pos);

             z_curr_pos = MCC1410.YK_get_command_pos(ZCH);
             GetZpos.Text = Convert.ToString(z_curr_pos);

             u_curr_pos = MCC1410.YK_get_command_pos(UCH);
             GetUpos.Text = Convert.ToString(u_curr_pos);
             //get current speed
             x_crrr_speed = MCC1410.YK_get_speed(XCH);
             GetXspeed.Text = Convert.ToString(x_crrr_speed);

             y_curr_speed = MCC1410.YK_get_speed(YCH);
             GetYspeed.Text = Convert.ToString(y_curr_speed);

             z_curr_speed = MCC1410.YK_get_speed(ZCH);
             GetZspeed.Text = Convert.ToString(z_curr_speed);

             u_curr_speed = MCC1410.YK_get_speed(UCH);
             GetUspeed.Text = Convert.ToString(u_curr_speed);


             label_check_input.Text = "IN1：" + Convert.ToString(MCC1410.YK_in_bit(1)) + ", IN2：" + Convert.ToString(MCC1410.YK_in_bit(2))
                           + ", IN3：" + Convert.ToString(MCC1410.YK_in_bit(3)) + ", IN4：" + Convert.ToString(MCC1410.YK_in_bit(4));

        }
        public void Initmcc1410Bcard()
        {
            short puls_output_val = 0;
            if ((AxisOutPlusAndDir.Checked == true)&&(OutPutLogicUpEn.Checked == true))//选择脉冲加方向
            {
                puls_output_val = 0;
            }
            else if((AxisOutPlusAndDir.Checked == true)&&(OutPutLogicDownEn.Checked == true))
            {
                puls_output_val = 1;
            }
            else if((AxisOutPlusAndPlus.Checked == true)&&(OutPutLogicUpEn.Checked == true))
            {
                puls_output_val = 2;
            }
            else if((AxisOutPlusAndPlus.Checked == true)&&(OutPutLogicDownEn.Checked == true))
            {
                puls_output_val = 3;
            }
            short couter_num = 0;
            for (couter_num = 0; couter_num < 4; couter_num++)
            {
                MCC1410.YK_set_pls_outmode(couter_num, puls_output_val);
                if (SdEn.Checked == true)
                {
                    MCC1410.YK_set_sd(couter_num,1);
                }
                else 
                {
                    MCC1410.YK_set_sd(couter_num,0);
                }
            }
        }
        public void UpdateControl()
        {
            if (AxisEnX.Checked == true)//x axis
            {
                if((motion_way == 1)||(motion_way == 3))   //postion,linemotion motion
                {
                    XstepPos.Enabled = true;
                }
                else if(motion_way == 2)     //lianxu motion
                {
                    XstepPos.Enabled = false;
                }
                else if (motion_way == 4)  // Home motion
                {
                    XstepPos.Enabled = false;
                }

                XpDir.Enabled = true;
                XnDir.Enabled = true;
                XpDir.Checked = true;
                XnDir.Checked = false;
                x_dir = 1;
            }
            else
            {
                XstepPos.Enabled = false;
                XpDir.Enabled = false;
                XnDir.Enabled = false;
            }

            if (AxisEnY.Checked == true)//y axis
            {
                if((motion_way == 1) || (motion_way == 3))   //postion,linemotion motion
                {
                    YstepPos.Enabled = true;
                }
                else if (motion_way == 2)     //lianxu motion
                {
                    YstepPos.Enabled = false;
                }
                else if (motion_way == 4)  // Home motion
                {
                    YstepPos.Enabled = false;
                }
                YpDir.Enabled = true;
                YnDir.Enabled = true;
                YpDir.Checked = true;
                YnDir.Checked = false;
                y_dir = 1;
            }
            else
            {
                YstepPos.Enabled = false;
                YpDir.Enabled = false;
                YnDir.Enabled = false;
            }

            if (AxisEnZ.Checked == true)//z axis
            {
                if((motion_way == 1) || (motion_way == 3))   //postion,linemotion motion
                {
                    ZstepPos.Enabled = true;
                }
                else if (motion_way == 2)     //lianxu motion
                {
                    ZstepPos.Enabled = false;
                }
                else if (motion_way == 4)  // Home motion
                {
                    ZstepPos.Enabled = false;
                }
                ZpDir.Enabled = true;
                ZnDir.Enabled = true;
                ZpDir.Checked = true;
                ZnDir.Checked = false;
                z_dir = 1;
            }
            else
            {
                ZstepPos.Enabled = false;
                ZpDir.Enabled = false;
                ZnDir.Enabled = false;
            }

            if(AxisEnU.Checked == true)//u axis
            {
                if ((motion_way == 1) || (motion_way == 3))   //postion,linemotion motion
                {
                    UstepPos.Enabled = true;
                }
                else if (motion_way == 2)     //lianxu motion
                {
                    UstepPos.Enabled = false;
                }
                else if (motion_way == 4)  // Home motion
                {
                    UstepPos.Enabled = false;
                }
                UpDir.Enabled = true;
                UnDir.Enabled = true;
                UpDir.Checked = true;
                UnDir.Checked = false;
                u_dir = 1;
            }
            else
            {
                UstepPos.Enabled = false;
                UpDir.Enabled = false;
                UnDir.Enabled = false;
            }
        }
        //x axis is select
        private void AxisEnX_CheckedChanged(object sender, EventArgs e)
        {
            UpdateControl();
        }
        //y axis is select
        private void AxisEnY_CheckedChanged(object sender, EventArgs e)
        {

            UpdateControl();
        }
        //z axis is select
        private void AxisEnZ_CheckedChanged(object sender, EventArgs e)
        {
            UpdateControl();
        }
        //u axis is select
        private void AxisEnU_CheckedChanged(object sender, EventArgs e)
        {
            UpdateControl();
        }
        //speed curve is select to T speed
        private void SpeedSetTcuve_CheckedChanged(object sender, EventArgs e)
        {
            if(SpeedSetTcuve.Checked == true)
            {
                SpeedSetScuve.Checked = false;
            }
        }
        //speed curve is select to S speed
        private void SpeedSetScuve_CheckedChanged(object sender, EventArgs e)
        {
            if(SpeedSetScuve.Checked == true)
            {
                SpeedSetTcuve.Checked = false;
            }
        }
        //per axis output plus mode is plus and dir 
        private void AxisOutPlusAndDir_CheckedChanged(object sender, EventArgs e)
        {
            if (AxisOutPlusAndDir.Checked == true)
            {
                AxisOutPlusAndPlus.Checked = false;
            }
        }
        //per axis output double plus
        private void AxisOutPlusAndPlus_CheckedChanged(object sender, EventArgs e)
        {
            if (AxisOutPlusAndPlus.Checked == true)
            {
                AxisOutPlusAndDir.Checked = false;
            }
        }
        //logical is effiect by up 
        private void OutPutLogicUpEn_CheckedChanged(object sender, EventArgs e)
        {
            if (OutPutLogicUpEn.Checked == true)
            {
                OutPutLogicDownEn.Checked = false;
            }
        }
        //logical is effiect by down
        private void OutPutLogicDownEn_CheckedChanged(object sender, EventArgs e)
        {
            if (OutPutLogicDownEn.Checked == true)
            {
                OutPutLogicUpEn.Checked = false;
            }
        }
        //SD is enabled
        private void SdEn_CheckedChanged(object sender, EventArgs e)
        {
            if(SdEn.Checked == true)
            {
                SdUnEn.Checked = false;
            }
        }
        //SD is unenabled
        private void SdUnEn_CheckedChanged(object sender, EventArgs e)
        {
            if(SdUnEn.Checked == true)
            {
                SdEn.Checked = false;
            }
        }
        //motion is postion mode;
        private void PosMove_CheckedChanged(object sender, EventArgs e)
        {
            if (PosMove.Checked == true)
            {
                motion_way = 1;
            }
            UpdateControl();
        }
        //motion is continue mode 
        private void ContinueMove_CheckedChanged(object sender, EventArgs e)
        {
            if(ContinueMove.Checked == true)
            {
                motion_way = 2;
            }
            UpdateControl();
        }
        //motion is Line mode
        private void LineMove_CheckedChanged(object sender, EventArgs e)
        {
            if(LineMove.Checked == true)
            {
                motion_way = 3;
            }
            UpdateControl();
        }
        //motion is Home mode
        private void HomeMove_CheckedChanged(object sender, EventArgs e)
        {
            if(HomeMove.Checked == true)
            {
                motion_way = 4;
            }
            UpdateControl();
        }
        //set x axis move dir is P dir
        private void XpDir_CheckedChanged(object sender, EventArgs e)
        {
            if(XpDir.Checked == true)
            {
                x_dir = 1;
                XnDir.Checked = false;
            }
        }
        //set x axis move dir is N dir
        private void XnDir_CheckedChanged(object sender, EventArgs e)
        {
            if(XnDir.Checked == true)
            {
                x_dir = -1;
                XpDir.Checked = false;
            }
        }
        //set y axis move dir is P dir
        private void YpDir_CheckedChanged(object sender, EventArgs e)
        {
            if(YpDir.Checked == true)
            {
                y_dir = 1;
                YnDir.Checked = false;
            }
        }
        //set y axis move dir is N dir
        private void YnDir_CheckedChanged(object sender, EventArgs e)
        {
            if(YnDir.Checked == true)
            {
                y_dir = -1;
                YpDir.Checked = false;
            }

        }
        //set z axis move dir is P dir
        private void ZpDir_CheckedChanged(object sender, EventArgs e)
        {
            if(ZpDir.Checked == true)
            {
                z_dir = 1;
                ZnDir.Checked = false;
            }
        }
        //set z axis move dir is N dir
        private void ZnDir_CheckedChanged(object sender, EventArgs e)
        {
            if(ZnDir.Checked == true)
            {
                z_dir = -1;
                ZpDir.Checked = false;
            }
        }
        //set u axis move dir is P dir
        private void UpDir_CheckedChanged(object sender, EventArgs e)
        {
            if(UpDir.Checked == true)
            {
                u_dir = 1;
                UnDir.Checked = false;
            }
        }
        //set u axis move dir is N dir
        private void UnDir_CheckedChanged(object sender, EventArgs e)
        {
            if(UnDir.Checked == true)
            {
                u_dir = -1;
                UpDir.Checked = false;
            }
        }
        // motion start
        private void Start_Click(object sender, EventArgs e)
        {
            Initmcc1410Bcard();
            if(motion_way == 1)//position moving 
            {
                PosMoveBegin();
            }
            else if(motion_way == 2) //contiue moving 
            {
                ContiueMoveBegin();
            }
            else if(motion_way == 3)//line moving
            {
                LineMoveBegin();
            }
            else if (motion_way == 4)//home moving 
            {
                HomeMoveBegin();
            }

        }
        private void PosMoveBegin()
        {
            if (AxisEnX.Checked == true)//x axis
            {
                if (MCC1410.YK_check_done(XCH) != 0)
                {
                    if(SpeedSetTcuve.Checked == true)//t cuve
                    {
                        MCC1410.YK_start_t_move(XCH,(x_dir)*(Convert.ToInt32(XstepPos.Text)),Convert.ToInt32(BeginSpeed.Text),Convert.ToInt32(DrvSpeed.Text),Convert.ToDouble(AccTime.Text));
                    }
                    else if(SpeedSetScuve.Checked == true)//s curve
                    {
                        MCC1410.YK_start_s_move(XCH, (x_dir)*(Convert.ToInt32(XstepPos.Text)),Convert.ToInt32(BeginSpeed.Text),Convert.ToInt32(DrvSpeed.Text),Convert.ToDouble(AccTime.Text));
                    }
                }
                else 
                {
                    MessageBox.Show("x轴正在运动中，不能下发指令", "警告");
                }
            }

            if (AxisEnY.Checked == true)//y axis
            {
                if (MCC1410.YK_check_done(YCH) != 0)
                {
                    if(SpeedSetTcuve.Checked == true)//t cuve
                    {
                        MCC1410.YK_start_t_move(YCH,(y_dir)*(Convert.ToInt32(YstepPos.Text)),Convert.ToInt32(BeginSpeed.Text),Convert.ToInt32(DrvSpeed.Text),Convert.ToDouble(AccTime.Text));
                    }
                    else if(SpeedSetScuve.Checked == true)//s curve
                    {
                        MCC1410.YK_start_s_move(YCH,(y_dir) *(Convert.ToInt32(YstepPos.Text)),Convert.ToInt32(BeginSpeed.Text),Convert.ToInt32(DrvSpeed.Text),Convert.ToDouble(AccTime.Text));
                    }
                }
                else
                {
                    MessageBox.Show("y轴正在运动中，不能下发指令", "警告");
                }
            }

            if (AxisEnZ.Checked == true)//z axis
            {
                if (MCC1410.YK_check_done(ZCH) != 0)
                {
                    if(SpeedSetTcuve.Checked == true)//t cuve
                    {
                        MCC1410.YK_start_t_move(ZCH,(z_dir)*(Convert.ToInt32(ZstepPos.Text)),Convert.ToInt32(BeginSpeed.Text),Convert.ToInt32(DrvSpeed.Text),Convert.ToDouble(AccTime.Text));
                    }
                    else if(SpeedSetScuve.Checked == true)//s curve
                    {
                        MCC1410.YK_start_s_move(ZCH,(z_dir)*(Convert.ToInt32(ZstepPos.Text)),Convert.ToInt32(BeginSpeed.Text),Convert.ToInt32(DrvSpeed.Text),Convert.ToDouble(AccTime.Text));
                    }
                }
                else
                {
                    MessageBox.Show("z轴正在运动中，不能下发指令", "警告");
                }
            }

            if (AxisEnU.Checked == true)//u axis
            {
                if (MCC1410.YK_check_done(UCH) != 0)
                {
                    if(SpeedSetTcuve.Checked == true)//t cuve
                    {
                        MCC1410.YK_start_t_move(UCH,(u_dir)*(Convert.ToInt32(UstepPos.Text)),Convert.ToInt32(BeginSpeed.Text),Convert.ToInt32(DrvSpeed.Text),Convert.ToDouble(AccTime.Text));
                    }
                    else if(SpeedSetScuve.Checked == true)//s curve
                    {
                        MCC1410.YK_start_s_move(UCH, (u_dir)*(Convert.ToInt32(UstepPos.Text)),Convert.ToInt32(BeginSpeed.Text),Convert.ToInt32(DrvSpeed.Text),Convert.ToDouble(AccTime.Text));
                    }
                }
                else
                {
                    MessageBox.Show("x轴正在运动中，不能下发指令", "警告");
                }
            }
        }
        private void ContiueMoveBegin()
        {
            if (AxisEnX.Checked == true)//x axis
            {
                if (MCC1410.YK_check_done(XCH) != 0)
                {
                    if(SpeedSetTcuve.Checked == true)//t cuve
                    {
                        MCC1410.YK_start_tv_move(XCH,Convert.ToInt32(BeginSpeed.Text),(x_dir)*(Convert.ToInt32(DrvSpeed.Text)),Convert.ToDouble(AccTime.Text));
                    }
                    else if(SpeedSetScuve.Checked == true)//s curve
                    {
                        MCC1410.YK_start_sv_move(XCH,Convert.ToInt32(BeginSpeed.Text),(x_dir)*(Convert.ToInt32(DrvSpeed.Text)),Convert.ToDouble(AccTime.Text));
                    }
                }
                else 
                {
                    MessageBox.Show("x轴正在运动中，不能下发指令", "警告");
                }
            }

            if (AxisEnY.Checked == true)//y axis
            {
                if (MCC1410.YK_check_done(YCH) != 0)
                {
                    if(SpeedSetTcuve.Checked == true)//t cuve
                    {
                        MCC1410.YK_start_tv_move(YCH,Convert.ToInt32(BeginSpeed.Text),(y_dir)*(Convert.ToInt32(DrvSpeed.Text)),Convert.ToDouble(AccTime.Text));
                    }
                    else if(SpeedSetScuve.Checked == true)//s curve
                    {
                        MCC1410.YK_start_sv_move(YCH,Convert.ToInt32(BeginSpeed.Text),(y_dir)*(Convert.ToInt32(DrvSpeed.Text)),Convert.ToDouble(AccTime.Text));
                    }
                }
                else
                {
                    MessageBox.Show("y轴正在运动中，不能下发指令", "警告");
                }
            }

            if (AxisEnZ.Checked == true)//z axis
            {
                if (MCC1410.YK_check_done(ZCH) != 0)
                {
                    if(SpeedSetTcuve.Checked == true)//t cuve
                    {
                        MCC1410.YK_start_tv_move(ZCH,Convert.ToInt32(BeginSpeed.Text),(z_dir)*(Convert.ToInt32(DrvSpeed.Text)),Convert.ToDouble(AccTime.Text));
                    }
                    else if(SpeedSetScuve.Checked == true)//s curve
                    {
                        MCC1410.YK_start_sv_move(ZCH,Convert.ToInt32(BeginSpeed.Text),(z_dir)*(Convert.ToInt32(DrvSpeed.Text)),Convert.ToDouble(AccTime.Text));
                    }
                }
                else
                {
                    MessageBox.Show("z轴正在运动中，不能下发指令", "警告");
                }
            }

            if (AxisEnU.Checked == true)//u axis
            {
                if (MCC1410.YK_check_done(UCH) != 0)
                {
                    if(SpeedSetTcuve.Checked == true)//t cuve
                    {
                        MCC1410.YK_start_tv_move(UCH,Convert.ToInt32(BeginSpeed.Text),(u_dir)*(Convert.ToInt32(DrvSpeed.Text)),Convert.ToDouble(AccTime.Text));
                    }
                    else if(SpeedSetScuve.Checked == true)//s curve
                    {
                        MCC1410.YK_start_sv_move(UCH,Convert.ToInt32(BeginSpeed.Text), (u_dir)*(Convert.ToInt32(DrvSpeed.Text)), Convert.ToDouble(AccTime.Text));
                    }
                }
                else
                {
                    MessageBox.Show("x轴正在运动中，不能下发指令", "警告");
                }
            }
        }
        private void LineMoveBegin()
        {
            short sum_axis_num = 0;
            short[] axis_no_arr = new short[4];
            int[] axis_pos_arr = new int[4];
            int i_couter = 0;
            for(i_couter = 0; i_couter < 4;i_couter++)
            {
                axis_no_arr[i_couter] = -1;
                axis_pos_arr[i_couter] = 0;
            }
            sum_axis_num = 0;
            if (AxisEnX.Checked == true)//x axis
            {
                axis_no_arr[sum_axis_num] = XCH;
                axis_pos_arr[sum_axis_num] = (x_dir)*(Convert.ToInt32(XstepPos.Text));
                sum_axis_num = Convert.ToInt16(sum_axis_num + 1);
            }

            if (AxisEnY.Checked == true)//y axis
            {
                axis_no_arr[sum_axis_num] = YCH;
                axis_pos_arr[sum_axis_num] = (y_dir)*(Convert.ToInt32(YstepPos.Text));
                sum_axis_num = Convert.ToInt16(sum_axis_num + 1);
            }

            if (AxisEnZ.Checked == true)//z axis
            {
                axis_no_arr[sum_axis_num] = ZCH;
                axis_pos_arr[sum_axis_num] = (z_dir)*(Convert.ToInt32(ZstepPos.Text));
                sum_axis_num = Convert.ToInt16(sum_axis_num + 1);
            }

            if (AxisEnU.Checked == true)//u axis
            {
                axis_no_arr[sum_axis_num] = UCH;
                axis_pos_arr[sum_axis_num] = (u_dir)*(Convert.ToInt32(UstepPos.Text));
                sum_axis_num = Convert.ToInt16(sum_axis_num + 1);
            }

            if(SpeedSetTcuve.Checked == true)//t cuve
            {
                MCC1410.YK_start_t_line(sum_axis_num, axis_no_arr,axis_pos_arr, Convert.ToInt32(BeginSpeed.Text),Convert.ToInt32(DrvSpeed.Text), Convert.ToDouble(AccTime.Text));
            }
            else if(SpeedSetScuve.Checked == true)//s curve
            {
                //无
            }
        }
        private void HomeMoveBegin()
        {
            if (AxisEnX.Checked == true)//x axis
            {
                if(MCC1410.YK_check_done(XCH) != 0)
                {
                    MCC1410.YK_home_move(XCH, Convert.ToInt32(BeginSpeed.Text), (x_dir) * (Convert.ToInt32(DrvSpeed.Text)), Convert.ToDouble(AccTime.Text));
                }
                else
                {
                    MessageBox.Show("x轴正在运动中，不能下发指令", "警告");
                }
            }

            if (AxisEnY.Checked == true)//y axis
            {
                if (MCC1410.YK_check_done(YCH) != 0)
                {
                    MCC1410.YK_home_move(YCH, Convert.ToInt32(BeginSpeed.Text), (y_dir) * (Convert.ToInt32(DrvSpeed.Text)), Convert.ToDouble(AccTime.Text));
                }
                else
                {
                    MessageBox.Show("y轴正在运动中，不能下发指令", "警告");
                }
            }

            if (AxisEnZ.Checked == true)//z axis
            {
                if (MCC1410.YK_check_done(ZCH) != 0)
                {
                    MCC1410.YK_home_move(ZCH, Convert.ToInt32(BeginSpeed.Text), (z_dir) * (Convert.ToInt32(DrvSpeed.Text)), Convert.ToDouble(AccTime.Text));
                }
                else
                {
                    MessageBox.Show("z轴正在运动中，不能下发指令", "警告");
                }
            }

            if (AxisEnU.Checked == true)//u axis
            {
                if (MCC1410.YK_check_done(UCH) != 0)
                {
                    MCC1410.YK_home_move(UCH, Convert.ToInt32(BeginSpeed.Text), (u_dir) * (Convert.ToInt32(DrvSpeed.Text)), Convert.ToDouble(AccTime.Text));
                }
                else
                {
                    MessageBox.Show("u轴正在运动中，不能下发指令", "警告");
                }
            }
        }
        //clear the current  coordinate pos 
        private void ClearPos_Click(object sender, EventArgs e)
        {
            if (AxisEnX.Checked == true)
            {
                MCC1410.YK_set_command_pos(XCH,0);
            }
            if (AxisEnY.Checked == true)
            {
                MCC1410.YK_set_command_pos(YCH,0);
            }
            if (AxisEnZ.Checked == true)
            {
                MCC1410.YK_set_command_pos(ZCH,0);
            }
            if (AxisEnU.Checked == true)
            {
                MCC1410.YK_set_command_pos(UCH,0);
            }
        }
        //立即停止
        private void ImmediateStop_Click(object sender, EventArgs e)
        {
            if (AxisEnX.Checked == true)
            {
                if (MCC1410.YK_check_done(XCH) == 0)
                {
                    MCC1410.YK_immediate_stop(XCH);
                }
            }
            if (AxisEnY.Checked == true)
            {
                if(MCC1410.YK_check_done(YCH) == 0)
                {
                    MCC1410.YK_immediate_stop(YCH);
                }
            }
            if (AxisEnZ.Checked == true)
            {
                if(MCC1410.YK_check_done(ZCH) == 0)
                {
                    MCC1410.YK_immediate_stop(ZCH);
                }
            }
            if (AxisEnU.Checked == true)
            {
                if(MCC1410.YK_check_done(UCH) == 0)
                {
                    MCC1410.YK_immediate_stop(UCH);
                }
            }
        }
        //减速停止
        private void DecelStop_Click(object sender, EventArgs e)
        {
            if (AxisEnX.Checked == true)
            {
                if (MCC1410.YK_check_done(XCH) == 0)
                {
                    MCC1410.YK_decel_stop(XCH);
                }
            }
            if (AxisEnY.Checked == true)
            {
                if (MCC1410.YK_check_done(YCH) == 0)
                {
                    MCC1410.YK_decel_stop(YCH);
                }
            }
            if (AxisEnZ.Checked == true)
            {
                if (MCC1410.YK_check_done(ZCH) == 0)
                {
                    MCC1410.YK_decel_stop(ZCH);
                }
            }
            if (AxisEnU.Checked == true)
            {
                if (MCC1410.YK_check_done(UCH) == 0)
                {
                    MCC1410.YK_decel_stop(UCH);
                }
            }
        }
        public void UpdateNewControlStates()
        {
            OutPut1.Text = (OutPut1.Checked ? "OUT1:高电平" : "OUT1:低电平");
            MCC1410.YK_out_bit(1,Convert.ToInt16(OutPut1.Checked ? 1:0));

            OutPut2.Text = (OutPut2.Checked ? "OUT2:高电平" : "OUT2:低电平");
            MCC1410.YK_out_bit(2,Convert.ToInt16(OutPut2.Checked ?1:0));

            OutPut3.Text = (OutPut3.Checked ? "OUT3:高电平" : "OUT2:低电平");
            MCC1410.YK_out_bit(3,Convert.ToInt16(OutPut3.Checked ?1:0));

            OutPut4.Text = (OutPut4.Checked ? "OUT4:高电平" : "OUT4:低电平");
            MCC1410.YK_out_bit(4,Convert.ToInt16(OutPut4.Checked ? 1:0));
        }
        //output,bit num is 1;
        private void OutPut1_CheckedChanged(object sender, EventArgs e)
        {
            UpdateNewControlStates();
        }
        //output,bit num is 2
        private void OutPut2_CheckedChanged(object sender, EventArgs e)
        {
            UpdateNewControlStates();
        }
        //output,bit num is 3
        private void OutPut3_CheckedChanged(object sender, EventArgs e)
        {
            UpdateNewControlStates();
        }
        //output,bit num is 4
        private void OutPut4_CheckedChanged(object sender, EventArgs e)
        {
            UpdateNewControlStates();
        }

        private void Form1_FormClosing(object sender, FormClosingEventArgs e)
        {
            timer1.Enabled = false;
        }
    }
}
