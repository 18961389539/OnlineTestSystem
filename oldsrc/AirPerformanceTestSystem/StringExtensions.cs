using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AirPerformanceTestSystem
{
    public static class StringExtensions
    {
        /// <summary>
        /// 判断字符串是否能被解析为数字（整数、小数、负数均可）
        /// </summary>
        public static bool IsNumeric(this string input)
        {
            // 空字符串或 null 直接返回 false
            if (string.IsNullOrEmpty(input))
                return false;

            // 使用 decimal.TryParse，能覆盖大多数数字格式
            // 如需支持科学记数法（如 "1.5e3"），可改用 double.TryParse
            return decimal.TryParse(input,
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture,
                out _);
        }
    }
}
