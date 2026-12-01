using GeminiVisionApp.Models;
using GeminiVisionApp.Services;
using Microsoft.AspNetCore.Mvc;

namespace GeminiVisionApp.Controllers;

[ApiController]
[Route("api/[controller]")]
public class VisionController : ControllerBase
{
    private readonly IGeminiVisionService _visionService;
    private readonly ILogger<VisionController> _logger;

    public VisionController(IGeminiVisionService visionService, ILogger<VisionController> logger)
    {
        _visionService = visionService ?? throw new ArgumentNullException(nameof(visionService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Приема качена снимка (multipart/form-data) и текстов промпт и връща описание от Gemini AI.
    /// </summary>
    [HttpPost("analyze")]
    public async Task<ActionResult<ImageAnalysisResult>> Analyze(
        [FromForm] IFormFile? image,
        [FromForm] string? prompt,
        [FromForm] string? model,
        CancellationToken cancellationToken = default)
    {
        if (image == null || image.Length == 0)
        {
            return BadRequest(new ImageAnalysisResult
            {
                Success = false,
                ErrorMessage = "Моля, изберете и качете валидно изображение."
            });
        }

        using var memoryStream = new MemoryStream();
        await image.CopyToAsync(memoryStream, cancellationToken);

        var request = new ImageAnalysisRequest
        {
            ImageBytes = memoryStream.ToArray(),
            MimeType = string.IsNullOrWhiteSpace(image.ContentType) ? "image/png" : image.ContentType,
            FileName = image.FileName,
            Prompt = string.IsNullOrWhiteSpace(prompt)
                ? "Опиши подробно какво се вижда на това изображение на български език. Посочи основните обекти, цветове, текст и контекст."
                : prompt,
            ModelName = string.IsNullOrWhiteSpace(model) ? "gemini-2.5-flash" : model
        };

        _logger.LogInformation("Анализиране на изображение '{FileName}' ({Size} байта) с модел {Model}",
            request.FileName, request.ImageBytes.Length, request.ModelName);

        var result = await _visionService.AnalyzeImageAsync(request, cancellationToken);
        if (!result.Success)
        {
            return BadRequest(result);
        }

        return Ok(result);
    }




    /// <summary>
    /// Сравнява две изображения чрез Gemini AI.
    /// </summary>
    [HttpPost("compare-images")]
    public async Task<ActionResult<ImageAnalysisResult>> CompareImages(
        [FromForm] IFormFile? firstImage,
        [FromForm] IFormFile? secondImage,
        [FromForm] string? prompt,
        [FromForm] string? model,
        CancellationToken cancellationToken = default)
    {
        // Проверка на първото изображение
        if (firstImage == null || firstImage.Length == 0)
        {
            return BadRequest(new
            {
                Success = false,
                ErrorMessage = "Моля, изберете първото изображение."
            });
        }

        // Проверка на второто изображение
        if (secondImage == null || secondImage.Length == 0)
        {
            return BadRequest(new
            {
                Success = false,
                ErrorMessage = "Моля, изберете второто изображение."
            });
        }

        // Прочитане на първото изображение
        using var firstStream = new MemoryStream();
        await firstImage.CopyToAsync(firstStream, cancellationToken);

        // Прочитане на второто изображение
        using var secondStream = new MemoryStream();
        await secondImage.CopyToAsync(secondStream, cancellationToken);

        // Създаване на заявка за сравнение
        var request = new ImageComparisonRequest
        {
            FirstImageBytes = firstStream.ToArray(),
            SecondImageBytes = secondStream.ToArray(),

            FirstMimeType = string.IsNullOrWhiteSpace(firstImage.ContentType)
                ? "image/png"
                : firstImage.ContentType,

            SecondMimeType = string.IsNullOrWhiteSpace(secondImage.ContentType)
                ? "image/png"
                : secondImage.ContentType,

            FirstFileName = firstImage.FileName,
            SecondFileName = secondImage.FileName,

            Prompt = string.IsNullOrWhiteSpace(prompt)
                ? "Сравни двете изображения и посочи основните прилики и разлики между тях."
                : prompt,

            ModelName = string.IsNullOrWhiteSpace(model)
                ? "gemini-3.5-flash-lite"
                : model
        };

        _logger.LogInformation(
            "Сравнение на изображения {FirstFile} и {SecondFile}",
            firstImage.FileName,
            secondImage.FileName);

        // Извикване на Gemini услугата
        var result = await _visionService.CompareImagesAsync(
            request,
            cancellationToken);

        if (!result.Success)
        {
            return BadRequest(result);
        }

        return Ok(result);
    }




    /// <summary>
    /// Сравнява резултатите от два различни Gemini модела
    /// при използване на едно и също изображение и prompt.
    /// </summary>
    [HttpPost("compare-models")]
    public async Task<IActionResult> CompareModels(
        [FromForm] IFormFile? image,
        [FromForm] string? prompt,
        CancellationToken cancellationToken = default)
    {
        if (image == null || image.Length == 0)
        {
            return BadRequest(new
            {
                Success = false,
                ErrorMessage = "Моля, изберете и качете валидно изображение."
            });
        }

        using var memoryStream = new MemoryStream();
        await image.CopyToAsync(memoryStream, cancellationToken);

        var imageBytes = memoryStream.ToArray();

        var commonPrompt = string.IsNullOrWhiteSpace(prompt)
            ? "Анализирай подробно изображението."
            : prompt;

        // Първи модел: Gemini Flash-Lite
        var flashRequest = new ImageAnalysisRequest
        {
            ImageBytes = imageBytes,
            MimeType = string.IsNullOrWhiteSpace(image.ContentType)
                ? "image/png"
                : image.ContentType,
            FileName = image.FileName,
            Prompt = commonPrompt,
            ModelName = "gemini-3.5-flash-lite"
        };

        // Втори модел: Gemini Flash
        var proRequest = new ImageAnalysisRequest
        {
            ImageBytes = imageBytes,
            MimeType = string.IsNullOrWhiteSpace(image.ContentType)
                ? "image/png"
                : image.ContentType,
            FileName = image.FileName,
            Prompt = commonPrompt,
            ModelName = "gemini-3.8-flash"
        };

        _logger.LogInformation(
            "Сравнение на Gemini модели за изображение {FileName}",
            image.FileName);

        // Изпълняваме заявките последователно
        var flashResult = await _visionService.AnalyzeImageAsync(
            flashRequest, cancellationToken);

        var proResult = await _visionService.AnalyzeImageAsync(
            proRequest, cancellationToken);

        return Ok(new
        {
            FlashResult = flashResult,
            ProResult = proResult
        });
    }



    /// <summary>
    /// Връща статус на услугата за проверка на работоспособността.
    /// </summary>
    [HttpGet("health")]
    public IActionResult Health()
    {
        return Ok(new
        {
            Status = "Healthy",
            Service = "Gemini Multimodal Vision API",
            Timestamp = DateTime.UtcNow
        });
    }
}
