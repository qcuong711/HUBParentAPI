using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Api.Application;
using Api.Application.Dtos;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class StudentsController : ControllerBase
{
    private readonly IStudentQueryService _service;
    private readonly IConfiguration _configuration;

    public StudentsController(
        IStudentQueryService service,
        IConfiguration configuration)
    {
        _service = service;
        _configuration = configuration;
    }

    /// <summary>
    /// Gets a searchable, paged student directory for the Hub Super Admin.
    /// </summary>
    [HttpGet("directory")]
    [ProducesResponseType(typeof(StudentDirectoryPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<StudentDirectoryPageDto>> GetDirectory(
        [FromQuery, Range(1, 1_000_000)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20,
        [FromQuery, StringLength(100)] string? search = null,
        [FromQuery] string view = "identity",
        [FromQuery] bool hasParentPhone = false,
        [FromQuery] bool hasAcademicResults = false,
        [FromQuery] string debtFilter = "all",
        [FromQuery, StringLength(20)] string? studyStatusId = null,
        [FromQuery, StringLength(500)] string? yearStudy = null,
        [FromQuery] string sortBy = "studentCode",
        [FromHeader(Name = "Authorization")] string? authorization = null,
        CancellationToken cancellationToken = default)
    {
        var authorizationFailure = ValidateExternalApiKey(authorization);
        if (authorizationFailure is not null) return authorizationFailure;

        debtFilter = debtFilter.Trim().ToLowerInvariant();
        if (debtFilter is not ("all" or "owing" or "clear"))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "debtFilter must be all, owing, or clear."
            });
        }

        view = view.Trim().ToLowerInvariant();
        if (view is not ("identity" or "personal" or "academic"))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "view must be identity, personal, or academic."
            });
        }

        sortBy = sortBy.Trim();
        if (sortBy is not ("studentCode" or "debt" or "academic"))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "sortBy must be studentCode, debt, or academic."
            });
        }

        string[] yearStudies = string.IsNullOrWhiteSpace(yearStudy)
            ? []
            : yearStudy.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        if (yearStudies.Length > 20 || yearStudies.Any(year => year.Length > 20))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "yearStudy supports at most 20 values of up to 20 characters each."
            });
        }

        return Ok(await _service.GetDirectoryAsync(
            search,
            page,
            pageSize,
            view,
            hasParentPhone,
            hasAcademicResults,
            debtFilter,
            string.IsNullOrWhiteSpace(studyStatusId) ? null : studyStatusId.Trim(),
            yearStudies,
            sortBy,
            cancellationToken));
    }

    /// <summary>
    /// Verifies whether a parent's phone matches either parent phone stored for
    /// the specified student. The phone value is never returned.
    /// </summary>
    [HttpPost("verify-parent-phone")]
    [ProducesResponseType(typeof(bool), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<bool>> VerifyParentPhone(
        [FromBody] VerifyParentPhoneRequest request,
        [FromHeader(Name = "Authorization")] string? authorization,
        CancellationToken cancellationToken)
    {
        var authorizationFailure = ValidateExternalApiKey(authorization);
        if (authorizationFailure is not null) return authorizationFailure;

        var studentCode = request.StudentCode.Trim();
        var phone = request.Phone.Trim();
        if (studentCode.Length == 0 || phone.Length == 0)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "StudentCode and Phone must not be blank."
            });
        }

        return Ok(await _service.IsParentPhoneMatchAsync(
            studentCode,
            phone,
            cancellationToken));
    }

    /// <summary>
    /// Gets registered courses and the student's total study load.
    /// </summary>
    [HttpGet("registrations/{studentCode}")]
    public async Task<IActionResult> GetRegistrations(
        string studentCode,
        [FromQuery] string? yearStudy,
        [FromQuery] string? termId)
    {
        return Ok(await _service.GetRegistrationsAsync(studentCode, yearStudy, termId));
    }

    /// <summary>
    /// Gets the latest study status and academic warning history.
    /// </summary>
    [HttpGet("study-status/{studentCode}")]
    [ProducesResponseType(typeof(IReadOnlyList<StudentStudyStatusDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStudyStatus(
        string studentCode,
        [FromQuery] string? yearStudy,
        [FromQuery] string? termId)
    {
        return Ok(await _service.GetStudyStatusesAsync(studentCode, yearStudy, termId));
    }

    /// <summary>
    /// Gets the student's study programs, majors, and specializations.
    /// </summary>
    [HttpGet("programs/{studentCode}")]
    public async Task<IActionResult> GetPrograms(string studentCode)
    {
        return Ok(await _service.GetProgramsAsync(studentCode));
    }

    /// <summary>
    /// Gets academic advisor contacts for the student's class.
    /// </summary>
    [HttpGet("advisor/{studentCode}")]
    public async Task<IActionResult> GetAdvisor(
        string studentCode,
        [FromQuery] string? yearStudy,
        [FromQuery] string? termId)
    {
        return Ok(await _service.GetAdvisorsAsync(studentCode, yearStudy, termId));
    }

    private static bool HasMatchingToken(string expected, string provided)
    {
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(provided));
    }

    private ActionResult? ValidateExternalApiKey(string? authorization)
    {
        var expectedToken = _configuration["EXTERNAL_API_TOKEN"];
        if (string.IsNullOrWhiteSpace(expectedToken))
        {
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "UIS student directory API key is not configured.");
        }

        const string bearerPrefix = "Bearer ";
        var authorizationValue = authorization?.Trim();
        if (authorizationValue is null
            || !authorizationValue.StartsWith(
                bearerPrefix,
                StringComparison.OrdinalIgnoreCase)
            || !HasMatchingToken(
                expectedToken,
                authorizationValue[bearerPrefix.Length..].Trim()))
        {
            Response.Headers["WWW-Authenticate"] = "Bearer";
            return Unauthorized(new ProblemDetails
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "A valid UIS API key is required."
            });
        }

        return null;
    }
}
