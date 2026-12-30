using System.Globalization;
using System.Text;

namespace DeCakes.Application.Common;

/// <summary>
/// Chuẩn hóa NFC an toàn cho dữ liệu người dùng gửi lên. <see cref="string.Normalize(NormalizationForm)"/> tốn thời gian
/// theo bình phương độ dài một dải dấu tổ hợp liền nhau, nên chuỗi có dải dài bất thường bị từ chối trước khi chuẩn hóa.
/// </summary>
public static class UnicodeText
{
    /// <summary>Ngưỡng Stream-Safe Text Format của Unicode (UAX #15); tiếng Việt chỉ cần tối đa 2 dấu.</summary>
    public const int MaxConsecutiveMarks = 30;

    public const string TooManyMarksMessage = "Có quá nhiều dấu liền nhau trên một ký tự.";

    /// <summary>Chuỗi NFC, hoặc null khi có hơn <see cref="MaxConsecutiveMarks"/> dấu tổ hợp liền nhau.</summary>
    public static string? ToNfcOrNull(string value)
    {
        var marks = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            marks = IsMark(rune) ? marks + 1 : 0;
            if (marks > MaxConsecutiveMarks) return null;
        }

        return value.Normalize(NormalizationForm.FormC);
    }

    // Ký tự chưa gán tính như dấu: ICU của máy chủ có thể theo bản Unicode mới hơn bảng phân loại của .NET.
    private static bool IsMark(Rune rune) => Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark
        or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or UnicodeCategory.OtherNotAssigned;
}
