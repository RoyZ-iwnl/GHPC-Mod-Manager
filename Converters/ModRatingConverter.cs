using GHPC_Mod_Manager.Models;
using GHPC_Mod_Manager.Services;
using System.Globalization;
using System.Windows.Data;

namespace GHPC_Mod_Manager.Converters;

/// <summary>仅为虚拟化列表已生成的卡片绑定评分，设备会话变更时重新求值。</summary>
public sealed class ModRatingConverter : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [ModViewModel mod, IModRatingService ratings, int session] && ratings.Session == session
            ? ratings.Observe(mod) : null;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
