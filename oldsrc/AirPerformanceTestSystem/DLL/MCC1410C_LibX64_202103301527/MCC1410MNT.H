//*****************MCC1410mnt.h*********************

#if !defined(__MCC1410MNT_H__)
#define __MCC1410MNT_H__

/*
#ifdef MCC1410DLL_API_EXPORTS
#define MCC1410DLL_API _declspec(dllexport)_stdcall
#else
#define MCC1410DLL_API _declspec(dllimport)_stdcall
#endif
*/

#ifdef MCC1410DLL_API_EXPORTS
#define MCC1410DLL_API __stdcall
#else
#define MCC1410DLL_API __stdcall
#endif

#ifdef __cplusplus
  extern "C" {
#endif
//////////////////初始化函数//////////////////////////////////////////////////////////////
 DWORD   MCC1410DLL_API  YK_board_init(void);
 DWORD   MCC1410DLL_API  YK_board_close(void);
 DWORD   MCC1410DLL_API  YK_get_base_addr(short CardNo);
 DWORD   MCC1410DLL_API  YK_get_irq_channel(short CardNo);
//////////////////脉冲输出设置函数////////////////////////////////////////////////////////
 DWORD   MCC1410DLL_API  YK_set_pls_outmode(short axis,short pls_outmode);
 //////////////////速度模式(连续运动)运动函数////////////////////////////////////////////////////////
 DWORD   MCC1410DLL_API  YK_start_tv_move(short axis,long StrVel,long MaxVel,double Tacc);
 DWORD   MCC1410DLL_API  YK_start_sv_move(short axis,long StrVel,long MaxVel,double Tacc);
 DWORD   MCC1410DLL_API  YK_get_speed(short axis);
 DWORD   MCC1410DLL_API  YK_change_speed(short axis,long NewVel);
 DWORD   MCC1410DLL_API  YK_decel_stop(short axis);
 DWORD   MCC1410DLL_API  YK_immediate_stop(short axis);
 //////////////////单轴位置(点位/定长 运动)模式函数///////////////////////////////////////////////////////////////////
 DWORD   MCC1410DLL_API  YK_start_t_move(short axis,long Dist, long StrVel,long MaxVel,double Tacc);
 DWORD   MCC1410DLL_API  YK_start_ta_move(short axis,long Pos, long StrVel,long MaxVel,double Tacc);
 DWORD   MCC1410DLL_API  YK_start_s_move(short axis,long Dist, long StrVel,long MaxVel,double Tacc);
 DWORD   MCC1410DLL_API  YK_start_sa_move(short axis,long Pos, long StrVel,long MaxVel,double Tacc);

 //////////////////线性插补(点位/定长 运动)函数//////////////////////////////////////////////////////////////////////////////////////////////////
 DWORD   MCC1410DLL_API  YK_start_t_line(short TotalAxis,short *AxisArray,long *DistArray,long StrVel, long MaxVel, double Tacc);
 DWORD   MCC1410DLL_API  YK_start_ta_line(short TotalAxis,short *AxisArray,long *PosArray,long StrVel, long MaxVel, double Tacc);
 //////////////////圆弧插补(点位/定长 运动)函数//////////////////////////////////////////////////////////////////////////////////////////////////
 DWORD   MCC1410DLL_API   YK_start_t_arc(short *AxisArray,long OffsetC1,long OffsetC2,double Angle,long StrVel,long MaxVel,double Tacc);
 //////////////////回原点函数/////////////////////////////////////////////////////////////////////////////////////////////////////////
 DWORD   MCC1410DLL_API  YK_home_move(short axis,long StrVel,long MaxVel,double Tacc);
 //////////////////运动状态检测函数////////////////////////////////////////////////////////////////////////////////////////////////////
 DWORD   MCC1410DLL_API  YK_check_done(short axis);
 //////////////////位置设定和读取函数///////////////////////////////////////////////////////////////////////////////////////////////////
 long    MCC1410DLL_API  YK_get_command_pos(short axis);
 long    MCC1410DLL_API  YK_set_command_pos(short axis,double mPos);
 //////////////////通用I/O函数//////////////////////////////////////////////////////////////////////////////////////////////////////////
 DWORD   MCC1410DLL_API  YK_out_bit(short BitNo,short BitData);
 DWORD   MCC1410DLL_API  YK_in_bit(short BitNo);
 DWORD   MCC1410DLL_API  YK_get_outbit(short BitNo);
 //////////////////专用I/O接口函数//////////////////////////////////////////////////////////////////////////////////////////////////////
 DWORD   MCC1410DLL_API  YK_set_sd(short axis ,short SdMode);
 DWORD   MCC1410DLL_API  YK_get_axis_status(short axis);
 //----------------------------------------------------------------------------------------------------------------
 DWORD   MCC1410DLL_API  YK_set_compare_pos(short axis,double cmpPos);
 DWORD   MCC1410DLL_API  YK_get_compare_pos(short axis,double *cmpPos);
 DWORD   MCC1410DLL_API  YK_set_compare_config(short axis,short cmpLogic,short outBit);
 DWORD   MCC1410DLL_API  YK_get_compare_config(short axis,short *cmpLogic,short *outBit);
 DWORD   MCC1410DLL_API  YK_set_compare_enable(short axis,short enable);
 DWORD   MCC1410DLL_API  YK_get_compare_enable(short axis,short *enable);
 DWORD   MCC1410DLL_API  YK_clear_compare_pos(short axis);
#ifdef __cplusplus
  }
#endif 

#endif //__MCC1410MNT_H__
