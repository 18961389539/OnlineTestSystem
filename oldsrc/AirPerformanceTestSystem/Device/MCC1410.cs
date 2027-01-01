using System;
using System.Collections.Generic;
using System.Text;
using System.Runtime.InteropServices;

namespace csMCC1410
{
    public class MCC1410
    {
        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_board_init", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_board_init();

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_board_close", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_board_close();

        [DllImport("MCC1410MNT.dll",EntryPoint = "YK_get_base_addr", CharSet = CharSet.Ansi,CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_get_base_addr(short CardNo);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_get_irq_channel", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_get_irq_channel(short CardNo);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_set_pls_outmode", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_set_pls_outmode(short axis, short pls_outmode);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_get_speed", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_get_speed(short axis);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_change_speed", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_change_speed(short axis, int NewVel);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_decel_stop", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_decel_stop(short axis);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_immediate_stop", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_immediate_stop(short axis);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_start_t_move", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_start_t_move(short axis, int Dist, int StrVel, int MaxVel, double Tacc);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_start_ta_move", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_start_ta_move(short axis, int Pos, int StrVel, int MaxVel, double Tacc);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_start_s_move", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_start_s_move(short axis, int Dist, int StrVel, int MaxVel, double Tacc);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_start_sa_move", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_start_sa_move(short axis, int Pos, int StrVel, int MaxVel, double Tacc);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_start_tv_move", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_start_tv_move(short axis, int StrVel, int MaxVel, double Tacc);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_start_sv_move", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_start_sv_move(short axis, int StrVel, int MaxVel, double Tacc);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_start_t_line", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_start_t_line(short TotalAxis,short[] AxisArray, int[] DistArray, int StrVel, int MaxVel, double Tacc);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_start_ta_line", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_start_ta_line(short TotalAxis, short[] AxisArray, int[] PosArray, int StrVel, int MaxVel, double Tacc);

        [DllImport("MCC1410MNT.dll",EntryPoint = "YK_start_t_arc",CharSet = CharSet.Ansi,CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_start_t_arc(ref short AxisArray, int OffsetC1, int OffsetC2, double Angle, int StrVel, int MaxVel, double Tacc);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_home_move", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_home_move(short axis, int StrVel, int MaxVel, double Tacc);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_check_done", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_check_done(short axis);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_get_command_pos", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_get_command_pos(short axis);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_set_command_pos", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_set_command_pos(short axis, double mPos);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_out_bit", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_out_bit(short BitNo, short BitData);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_in_bit", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_in_bit(short BitNo);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_get_outbit", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_get_outbit(short BitNo);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_set_sd", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_set_sd(short axis, short SdMode);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_get_axis_status", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_get_axis_status(short axis);
        //-----------------------------------------------------------------------------
        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_set_compare_pos", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int  YK_set_compare_pos(short axis,double cmpPos);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_get_compare_pos", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int  YK_get_compare_pos(short axis,ref double cmpPos);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_set_compare_config", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int  YK_set_compare_config(short axis,short cmpLogic,short outBit);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_get_compare_config", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int  YK_get_compare_config(short axis,ref short cmpLogic,ref short outBit);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_set_compare_enable", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int  YK_set_compare_enable(short axis,short enable);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_get_compare_enable", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int  YK_get_compare_enable(short axis,ref short enable);

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_clear_compare_pos", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int  YK_clear_compare_pos(short axis);
        //----------------------------------------------------------------------------------------------
        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_get_card_version", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int  YK_get_card_version(short axis,ref uint CardVersion);	//读取控制卡硬件版本

        [DllImport("MCC1410MNT.dll", EntryPoint = "YK_get_card_lib_version", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern int YK_get_card_lib_version(ref uint LibVer);	//读取控制卡动态库版本

    }
}
