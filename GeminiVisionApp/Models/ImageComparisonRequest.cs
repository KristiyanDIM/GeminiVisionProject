
namespace GeminiVisionApp.Models;

/// <summary>
/// Модел за заявка за сравнение на две изображения.
/// </summary>
public class ImageComparisonRequest
{
    public byte[] FirstImageBytes { get; set; } = Array.Empty<byte>();

    public byte[] SecondImageBytes { get; set; } = Array.Empty<byte>();

    public string FirstMimeType { get; set; } = "image/png";

    public string SecondMimeType { get; set; } = "image/png";

    public string FirstFileName { get; set; } = string.Empty;

    public string SecondFileName { get; set; } = string.Empty;

    public string Prompt { get; set; } =
        "Сравни двете изображения и посочи приликите и разликите между тях.";

    public string ModelName { get; set; } = "gemini-3.5-flash-lite";
}
