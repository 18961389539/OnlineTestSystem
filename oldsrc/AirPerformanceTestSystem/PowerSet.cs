

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AirPerformanceTestSystem
{
    public class PowerSet
    {
        /// <summary>
        /// 直流电压小数位数
        /// </summary>
        public int DCVDecimalPlaces { get; set; }
        /// <summary>
        /// 直流电压补偿
        /// </summary>
        public float DCVCompensation { get; set; }
        /// <summary>
        /// 交流电压小数位数
        /// </summary>
        public int ACVDecimalPlaces { get; set; }
        public int UseDCPower { get; set; }

        public int UseACPower { get; set; }
    }
}
