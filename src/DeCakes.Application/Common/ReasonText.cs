using System.Text;

namespace DeCakes.Application.Common;

/// <summary>
/// Lý do do người dùng nhập (từ chối, hủy, rút): trim, chuẩn hóa NFC, tối đa 500 ký tự Unicode như VARCHAR(500) utf8mb4;
/// cho phép xuống dòng và tab. Rỗng thành null; bắt buộc hay không do nơi gọi quyết định.
/// </summary>
public static class ReasonText
{
    public const int MaxLength = 500;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string? Normalize(string? raw, Dictionary<string, string[]> errors, string field = "reason")
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value)) return null;

        try
        {
            // UTF-16 lỗi (surrogate lẻ) sẽ bị driver thay bằng U+FFFD: từ chối thay vì lưu sai.
            value = UnicodeText.ToNfcOrNull(value);
            if (value is null)
            {
                errors[field] = [UnicodeText.TooManyMarksMessage];
                return null;
            }

            StrictUtf8.GetByteCount(value);
        }
        catch (ArgumentException)
        {
            errors[field] = ["Lý do chứa ký tự Unicode không hợp lệ."];
            return null;
        }

        if (value.EnumerateRunes().Count() > MaxLength
            || value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
        {
            errors[field] = [$"Lý do tối đa {MaxLength} ký tự, không chứa ký tự điều khiển ngoài xuống dòng và tab."];
            return null;
        }

        return value;
    }
}
