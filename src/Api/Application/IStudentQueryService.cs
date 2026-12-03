using Api.Application.Dtos;

namespace Api.Application;

public interface IStudentQueryService
{
    Task<bool> IsParentPhoneMatchAsync(
        string studentCode,
        string phone,
        CancellationToken cancellationToken);
    Task<StudentDirectoryPageDto> GetDirectoryAsync(
        string? search,
        int page,
        int pageSize,
        string view,
        bool hasParentPhone,
        bool hasAcademicResults,
        string debtFilter,
        string? studyStatusId,
        IReadOnlyList<string> yearStudies,
        string sortBy,
        CancellationToken cancellationToken);
    Task<StudentRegistrationsDto> GetRegistrationsAsync(string studentCode, string? yearStudy, string? termId);
    Task<IReadOnlyList<StudentStudyStatusDto>> GetStudyStatusesAsync(string studentCode, string? yearStudy, string? termId);
    Task<IReadOnlyList<StudentProgramDto>> GetProgramsAsync(string studentCode);
    Task<IReadOnlyList<AdvisorDto>> GetAdvisorsAsync(string studentCode, string? yearStudy, string? termId);
}
