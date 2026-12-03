namespace Api.Domain.Entities;

public class StudentDirectoryRecord
{
    public string StudentID { get; set; } = string.Empty;
    public string? LastName { get; set; }
    public string? MiddleName { get; set; }
    public string? FirstName { get; set; }
}
