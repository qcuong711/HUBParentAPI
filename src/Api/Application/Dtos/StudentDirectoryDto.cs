namespace Api.Application.Dtos;

/// <summary>Thông tin cơ bản của sinh viên trong danh bạ UIS.</summary>
public class StudentDirectoryItemDto
{
    public string StudentID { get; set; } = default!;
    public string FullName { get; set; } = string.Empty;
    public string? BirthDay { get; set; }
    public bool? Gender { get; set; }
    public string? BirthPlace { get; set; }
    public string? PermanentResidence { get; set; }
    public string? MobilePhone { get; set; }
    public string? Email { get; set; }
    public string? ContactAddress { get; set; }
    public string? FatherName { get; set; }
    public string? FatherMobilePhone { get; set; }
    public string? MotherName { get; set; }
    public string? MotherMobilePhone { get; set; }
    public string? ContactPersonName { get; set; }
    public string? ContactPersonPhone { get; set; }
    public string? ContactPersonAddress { get; set; }
    public decimal? OutstandingDebtAmount { get; set; }
    public decimal? AverageGatherScore10 { get; set; }
    public decimal? AverageGatherScore4 { get; set; }
    public bool HasAcademicResults { get; set; }
    public string? StudyStatusID { get; set; }
    public string? StudyStatusName { get; set; }
    public bool? IsFail { get; set; }
    public string? StatusYearStudy { get; set; }
    public string? StatusTermID { get; set; }
    public int? NumberOfCreditsFails { get; set; }
    public DateTime? AcademicUpdatedAt { get; set; }
}

/// <summary>Trạng thái học vụ có thể dùng để lọc danh bạ.</summary>
public class StudentDirectoryStatusOptionDto
{
    public string StudyStatusID { get; set; } = default!;
    public string StudyStatusName { get; set; } = string.Empty;
}

/// <summary>Danh sách sinh viên được phân trang.</summary>
public class StudentDirectoryPageDto
{
    public IReadOnlyList<StudentDirectoryItemDto> Items { get; set; } = [];
    public IReadOnlyList<StudentDirectoryStatusOptionDto> StudyStatusOptions { get; set; } = [];
    public IReadOnlyList<string> YearStudyOptions { get; set; } = [];
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int Total { get; set; }
    public int TotalPages { get; set; }
}
