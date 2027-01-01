using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using DecryptVerifyNetLib;

namespace AirPerformanceTestSystem
{
    static class Program
    {
            [STAThread]
            static void Main()
            {
                try
                {
                    //Get   the   running   instance.   
                    Process instance = RunningInstance();
                    if (instance == null)
                    {
                        Application.EnableVisualStyles();   //这两行实现 可视风格   
                        Application.DoEvents();
                        //Verify vf = new Verify();
                        //int i =vf.VerifyIsValid();
                        //if (i == 1)
                        //{
                            frmSplash fs = new frmSplash();
                            if (fs.ShowDialog() == DialogResult.OK)
                            {
                                //There   isn't   another   instance,   show   our   form.   
                                Application.Run(new frmTest());
                            }
                        //}
                        //else
                        //{
                        //    MessageBox.Show("软件已过期，无法启动，请联系供应商！");
                        //    Application.Exit();
                        //}
                    }
                    else
                    {
                        //There   is   another   instance   of   this   process. 
                        MessageBox.Show("程序已经打开，请不要重复打开程序！", "程序重复打开提示", MessageBoxButtons.OK);
                        Application.Exit();
                    }
                }
                catch (Exception ex)
                {
                   MessageBox.Show("程序出错:"+ex.Message);
                }
            }

            public static Process RunningInstance()
            {

                Process current = Process.GetCurrentProcess();
                Process[] processes = Process.GetProcessesByName(current.ProcessName);
                //Loop   through   the   running   processes   in   with   the   same   name   
                foreach (Process process in processes)
                {
                    //Ignore   the   current   process   
                    if (process.Id != current.Id)
                    {
                        //Make   sure   that   the   process   is   running   from   the   exe   file.   

                        if (Assembly.GetExecutingAssembly().Location.Replace("/", "\\") == current.MainModule.FileName)
                        {
                            //Return   the   other   process   instance.   
                            return process;
                        }
                    }
                }
                //No   other   instance   was   found,   return   null. 
                return null;
            }



        }
    }

