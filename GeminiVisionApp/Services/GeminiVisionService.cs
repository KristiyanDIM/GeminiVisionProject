using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GeminiVisionApp.Models;
using Microsoft.Extensions.Options;

namespace GeminiVisionApp.Services;

/// <summary>
/// Имплементация на услугата за мултимодален анализ на изображения чрез Google Gemini REST API.
/// </summary>
public class GeminiVisionService : IGeminiVisionService
{
    private readonly HttpClient _httpClient;
    private readonly GeminiOptions _options;
    private readonly ILogger<GeminiVisionService> _logger;

    private static readonly HashSet<string> SupportedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png",
        "image/jpeg",
        "image/jpg",
        "image/webp",
        "image/gif"
    };

    public GeminiVisionService(
        HttpClient httpClient,
        IOptions<GeminiOptions> options,
        ILogger<GeminiVisionService> logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<ImageAnalysisResult> AnalyzeImageAsync(
        ImageAnalysisRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        var stopwatch = Stopwatch.StartNew();

        // Валидация на изображението
        if (request.ImageBytes == null || request.ImageBytes.Length == 0)
        {
            return new ImageAnalysisResult
            {
                Success = false,
                ErrorMessage = "Липсват данни за изображението (празен файл)."
            };
        }

        // Валидация на MIME типа
        var mimeType = string.IsNullOrWhiteSpace(request.MimeType) ? "image/png" : request.MimeType.Trim();
        if (!SupportedMimeTypes.Contains(mimeType))
        {
            return new ImageAnalysisResult
            {
                Success = false,
                ErrorMessage = $"Неподдържан формат на изображението: {mimeType}. Поддържани са PNG, JPEG, WEBP и GIF."
            };
        }

        if (mimeType.Equals("image/jpg", StringComparison.OrdinalIgnoreCase))
        {
            mimeType = "image/jpeg";
        }

        // Валидация на API ключа
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            return new ImageAnalysisResult
            {
                Success = false,
                ErrorMessage = "Не е конфигуриран Gemini API ключ."
            };
        }

        var model = string.IsNullOrWhiteSpace(request.ModelName)
            ? _options.DefaultModel
            : request.ModelName.Trim();


        var userPrompt = string.IsNullOrWhiteSpace(request.Prompt)
     ? "Анализирай предоставеното изображение."
     : request.Prompt.Trim();

        var prompt = userPrompt + """

    Върни резултата единствено като валиден JSON обект.
    Използвай точно следните имена на полетата на английски език:

    {
      "description": "Подробно описание на изображението на български език",
      "main_objects": [
        {
          "name": "Име на обекта",
          "details": "Подробно описание на обекта",
          "colors": ["цвят 1", "цвят 2"]
        }
      ],
      "colors": ["основен цвят 1", "основен цвят 2"],
      "inscriptions": [
        {
          "text": "Разпознат надпис",
          "location": "Местоположение на надписа"
        }
      ],
      "context": "Контекст на изображението"
    }

    Правила:
    1. Всички стойности трябва да бъдат на български език.
    2. Имената на JSON полетата трябва да останат точно както са зададени.
    3. main_objects задължително трябва да бъде масив.
    4. inscriptions задължително трябва да бъде масив.
    5. Не променяй структурата на JSON обекта.
    6. Не добавяй Markdown, коментари или текст извън JSON.
    7. Ако няма разпознати обекти, върни празен масив за main_objects.
    8. Ако няма разпознати надписи, върни празен масив за inscriptions.
    """;


        var base64Image = Convert.ToBase64String(request.ImageBytes);

        // Формиране на JSON payload за generateContent
        var payload = new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { text = prompt },
                        new
                        {
                            inline_data = new
                            {
                                mime_type = mimeType,
                                data = base64Image
                            }
                        }
                    }
                }
            },

             // Конфигурация за структуриран JSON отговор
            generationConfig = new
            {
                responseMimeType = "application/json"
            }
        };

        var jsonPayload = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        var baseUrl = _options.BaseUrl.TrimEnd('/');
        var endpointUrl = $"{baseUrl}/{model}:generateContent?key={Uri.EscapeDataString(_options.ApiKey)}";

        try
        {
            using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            using var response = await _httpClient.PostAsync(endpointUrl, content, cancellationToken);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            stopwatch.Stop();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Gemini API върна грешка {StatusCode}: {Body}", response.StatusCode, responseBody);
                return new ImageAnalysisResult
                {
                    Success = false,
                    ModelUsed = model,
                    PromptUsed = prompt,
                    MimeType = mimeType,
                    ImageSizeBytes = request.ImageBytes.Length,
                    ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
                    ErrorMessage = $"Грешка от Gemini API ({(int)response.StatusCode}): {ExtractApiError(responseBody)}"
                };
            }

            var extractedText = ExtractTextFromResponse(responseBody);
            if (string.IsNullOrWhiteSpace(extractedText))
            {
                return new ImageAnalysisResult
                {
                    Success = false,
                    ModelUsed = model,
                    PromptUsed = prompt,
                    MimeType = mimeType,
                    ImageSizeBytes = request.ImageBytes.Length,
                    ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
                    ErrorMessage = "Моделът не върна текстово описание в отговора."
                };
            }
            // Проверка дали полученият отговор е валиден JSON обект
            try
            {
                using var jsonDocument = JsonDocument.Parse(extractedText);

                if (jsonDocument.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException(
                        "Полученият резултат не е JSON обект.");
                }
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(
                    ex,
                    "Невалиден JSON от Gemini: {Text}",
                    extractedText);

                return new ImageAnalysisResult
                {
                    Success = false,
                    ModelUsed = model,
                    PromptUsed = prompt,
                    MimeType = mimeType,
                    ImageSizeBytes = request.ImageBytes.Length,
                    ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
                    ErrorMessage = "Полученият отговор не е валиден JSON обект."
                };
            }

            return new ImageAnalysisResult
            {
                Success = true,
                Description = extractedText,
                ModelUsed = model,
                PromptUsed = prompt,
                MimeType = mimeType,
                ImageSizeBytes = request.ImageBytes.Length,
                ElapsedMilliseconds = stopwatch.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Изключение при комуникация с Gemini API.");
            return new ImageAnalysisResult
            {
                Success = false,
                ModelUsed = model,
                PromptUsed = prompt,
                MimeType = mimeType,
                ImageSizeBytes = request.ImageBytes.Length,
                ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
                ErrorMessage = $"Грешка при свързване с Gemini API: {ex.Message}"
            };
        }
    }



    public async Task<ImageAnalysisResult> CompareImagesAsync(
        ImageComparisonRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        var stopwatch = Stopwatch.StartNew();

        // Проверка на първото изображение
        if (request.FirstImageBytes == null ||
            request.FirstImageBytes.Length == 0)
        {
            return new ImageAnalysisResult
            {
                Success = false,
                ErrorMessage = "Липсва първото изображение."
            };
        }

        // Проверка на второто изображение
        if (request.SecondImageBytes == null ||
            request.SecondImageBytes.Length == 0)
        {
            return new ImageAnalysisResult
            {
                Success = false,
                ErrorMessage = "Липсва второто изображение."
            };
        }

        // Проверка на MIME типовете
        var firstMimeType = string.IsNullOrWhiteSpace(request.FirstMimeType)
            ? "image/png"
            : request.FirstMimeType.Trim();

        var secondMimeType = string.IsNullOrWhiteSpace(request.SecondMimeType)
            ? "image/png"
            : request.SecondMimeType.Trim();

        if (!SupportedMimeTypes.Contains(firstMimeType) ||
            !SupportedMimeTypes.Contains(secondMimeType))
        {
            return new ImageAnalysisResult
            {
                Success = false,
                ErrorMessage = "Едно или двете изображения са във неподдържан формат."
            };
        }

        if (firstMimeType.Equals("image/jpg", StringComparison.OrdinalIgnoreCase))
        {
            firstMimeType = "image/jpeg";
        }

        if (secondMimeType.Equals("image/jpg", StringComparison.OrdinalIgnoreCase))
        {
            secondMimeType = "image/jpeg";
        }

        // Проверка на API ключа
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            return new ImageAnalysisResult
            {
                Success = false,
                ErrorMessage = "Не е конфигуриран Gemini API ключ."
            };
        }

        var model = string.IsNullOrWhiteSpace(request.ModelName)
            ? _options.DefaultModel
            : request.ModelName.Trim();

        var userPrompt = string.IsNullOrWhiteSpace(request.Prompt)
            ? "Сравни двете изображения и посочи приликите и разликите между тях."
            : request.Prompt.Trim();

        // Инструкция за структуриран JSON отговор
        var prompt = userPrompt + """

        Анализирай двете изображения поотделно и ги сравни.
        Върни резултата единствено като валиден JSON обект
        със следната структура:

        {
          "description": "Общо описание на двете изображения",
          "similarities": [
            "Прилика между двете изображения"
          ],
          "differences": [
            "Разлика между двете изображения"
          ],
          "conclusion": "Обобщение на сравнението"
        }

        Правила:
        1. Всички стойности трябва да бъдат на български език.
        2. Имената на JSON полетата трябва да останат точно както са зададени.
        3. similarities и differences задължително трябва да бъдат масиви.
        4. Не променяй структурата на JSON обекта.
        5. Не добавяй Markdown или текст извън JSON.
        6. Посочвай само реално видими прилики и разлики.
        7. Ако няма установени прилики или разлики, върни празен масив.
        """;

        var firstBase64 = Convert.ToBase64String(request.FirstImageBytes);
        var secondBase64 = Convert.ToBase64String(request.SecondImageBytes);

        // Двете изображения се изпращат в една заявка
        var payload = new
        {
            contents = new[]
            {
            new
            {
                parts = new object[]
                {
                    new { text = prompt },
                    new
                    {
                        inline_data = new
                        {
                            mime_type = firstMimeType,
                            data = firstBase64
                        }
                    },
                    new
                    {
                        inline_data = new
                        {
                            mime_type = secondMimeType,
                            data = secondBase64
                        }
                    }
                }
            }
        },
            generationConfig = new
            {
                responseMimeType = "application/json"
            }
        };

        var jsonPayload = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

        var baseUrl = _options.BaseUrl.TrimEnd('/');
        var endpointUrl =
            $"{baseUrl}/{model}:generateContent?key={Uri.EscapeDataString(_options.ApiKey)}";

        try
        {
            using var content = new StringContent(
                jsonPayload,
                Encoding.UTF8,
                "application/json");

            using var response = await _httpClient.PostAsync(
                endpointUrl,
                content,
                cancellationToken);

            var responseBody = await response.Content.ReadAsStringAsync(
                cancellationToken);

            stopwatch.Stop();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Gemini API върна грешка при сравнение {StatusCode}: {Body}",
                    response.StatusCode,
                    responseBody);

                return new ImageAnalysisResult
                {
                    Success = false,
                    ModelUsed = model,
                    PromptUsed = prompt,
                    MimeType = $"{firstMimeType}, {secondMimeType}",
                    ImageSizeBytes = request.FirstImageBytes.Length +
                                     request.SecondImageBytes.Length,
                    ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
                    ErrorMessage =
                        $"Грешка от Gemini API ({(int)response.StatusCode}): " +
                        ExtractApiError(responseBody)
                };
            }

            var extractedText = ExtractTextFromResponse(responseBody);

            if (string.IsNullOrWhiteSpace(extractedText))
            {
                return new ImageAnalysisResult
                {
                    Success = false,
                    ModelUsed = model,
                    PromptUsed = prompt,
                    ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
                    ErrorMessage = "Gemini не върна резултат от сравнението."
                };
            }

            // Проверка за валиден JSON обект
            try
            {
                using var jsonDocument = JsonDocument.Parse(extractedText);

                if (jsonDocument.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException("Резултатът не е JSON обект.");
                }

                var requiredFields = new[]
                {
                "description",
                "similarities",
                "differences",
                "conclusion"
            };

                foreach (var field in requiredFields)
                {
                    if (!jsonDocument.RootElement.TryGetProperty(field, out _))
                    {
                        throw new JsonException(
                            $"Липсва задължителното поле: {field}");
                    }
                }
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(
                    ex,
                    "Невалиден JSON при сравнение на изображения: {Text}",
                    extractedText);

                return new ImageAnalysisResult
                {
                    Success = false,
                    ModelUsed = model,
                    PromptUsed = prompt,
                    ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
                    ErrorMessage = "Gemini върна невалиден JSON резултат."
                };
            }

            return new ImageAnalysisResult
            {
                Success = true,
                Description = extractedText,
                ModelUsed = model,
                PromptUsed = prompt,
                MimeType = $"{firstMimeType}, {secondMimeType}",
                ImageSizeBytes = request.FirstImageBytes.Length +
                                 request.SecondImageBytes.Length,
                ElapsedMilliseconds = stopwatch.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();

            _logger.LogError(
                ex,
                "Грешка при сравнение на две изображения чрез Gemini API.");

            return new ImageAnalysisResult
            {
                Success = false,
                ModelUsed = model,
                PromptUsed = prompt,
                ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
                ErrorMessage = $"Грешка при свързване с Gemini API: {ex.Message}"
            };
        }
    }




    public static string ExtractTextFromResponse(string jsonResponse)
    {
        if (string.IsNullOrWhiteSpace(jsonResponse))
            return string.Empty;

        using var doc = JsonDocument.Parse(jsonResponse);
        var root = doc.RootElement;

        if (root.TryGetProperty("candidates", out var candidates) &&
            candidates.ValueKind == JsonValueKind.Array &&
            candidates.GetArrayLength() > 0)
        {
            var firstCandidate = candidates[0];
            if (firstCandidate.TryGetProperty("content", out var content) &&
                content.TryGetProperty("parts", out var parts) &&
                parts.ValueKind == JsonValueKind.Array)
            {
                var sb = new StringBuilder();
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("text", out var textProp) &&
                        textProp.ValueKind == JsonValueKind.String)
                    {
                        sb.AppendLine(textProp.GetString());
                    }
                }
                return sb.ToString().Trim();
            }
        }

        return string.Empty;
    }

    private static string ExtractApiError(string jsonResponse)
    {
        if (string.IsNullOrWhiteSpace(jsonResponse))
            return "Празен отговор от сървъра.";

        try
        {
            using var doc = JsonDocument.Parse(jsonResponse);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msg))
            {
                return msg.GetString() ?? jsonResponse;
            }
        }
        catch
        {
            // Игнориране на грешка при парсване на грешката
        }

        return jsonResponse;
    }
}
