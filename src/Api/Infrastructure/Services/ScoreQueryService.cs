using System.Data;
using Microsoft.EntityFrameworkCore;
using Api.Application;
using Api.Application.Dtos;
using Api.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;

namespace Api.Infrastructure.Services;

public class ScoreQueryService : IScoreQueryService
{
    private readonly AppDbContext _db;
    public ScoreQueryService(AppDbContext db) { _db = db; }

    public async Task<IReadOnlyList<DetailedStudyUnitScoreDto>> GetStudyUnitScoresDetailedAsync(string studentCode)
    {
        try
        {
            var scores = await _db.StudentStudyUnits.AsNoTracking()
                .Where(x => x.StudentID == studentCode)
                .ToListAsync();
            if (scores.Count == 0)
            {
                return [];
            }

            var unitIds = scores.Select(x => x.StudyUnitID).Distinct().ToArray();
            var units = await _db.StudyUnits.AsNoTracking()
                .Where(x => unitIds.Contains(x.StudyUnitID))
                .ToListAsync();
            var unitById = units.ToDictionary(x => x.StudyUnitID, StringComparer.OrdinalIgnoreCase);

            var curriculumIds = units
                .Where(x => x.CurriculumID != null)
                .Select(x => x.CurriculumID!)
                .Distinct()
                .ToArray();
            var curricula = await _db.Curriculums.AsNoTracking()
                .Where(x => curriculumIds.Contains(x.CurriculumID))
                .ToDictionaryAsync(x => x.CurriculumID, StringComparer.OrdinalIgnoreCase);

            var typeIds = units
                .Where(x => x.StudyTypeID != null)
                .Select(x => x.StudyTypeID!)
                .Distinct()
                .ToArray();
            var types = await _db.StudyTypes.AsNoTracking()
                .Where(x => typeIds.Contains(x.StudyTypeID))
                .ToDictionaryAsync(x => x.StudyTypeID, StringComparer.OrdinalIgnoreCase);

            var statuses = await _db.StudentStudyStatuses.AsNoTracking()
                .Where(x => x.StudentID == studentCode)
                .ToListAsync();
            var statusByTerm = statuses
                .GroupBy(x => TermKey(x.YearStudy, x.TermID))
                .ToDictionary(
                    x => x.Key,
                    x => x.OrderByDescending(y => y.UpdateDate).First(),
                    StringComparer.Ordinal);

            var classIds = statuses
                .Where(x => x.ClassStudentID != null)
                .Select(x => x.ClassStudentID!)
                .Distinct()
                .ToArray();
            var classes = await _db.ClassStudents.AsNoTracking()
                .Where(x => classIds.Contains(x.ClassStudentID))
                .ToDictionaryAsync(x => x.ClassStudentID, StringComparer.OrdinalIgnoreCase);

            var programIds = statuses
                .Where(x => x.StudyProgramID != null)
                .Select(x => x.StudyProgramID!)
                .Distinct()
                .ToArray();
            var programs = await _db.StudyPrograms.AsNoTracking()
                .Where(x => programIds.Contains(x.StudyProgramID))
                .ToDictionaryAsync(x => x.StudyProgramID, StringComparer.OrdinalIgnoreCase);

            return scores.Select(score =>
            {
                unitById.TryGetValue(score.StudyUnitID, out var unit);
                var status = unit != null && statusByTerm.TryGetValue(
                    TermKey(unit.YearStudy, unit.TermID), out var matchedStatus)
                    ? matchedStatus
                    : null;
                var curriculum = unit?.CurriculumID != null && curricula.TryGetValue(unit.CurriculumID, out var matchedCurriculum)
                    ? matchedCurriculum
                    : null;
                var studyType = unit?.StudyTypeID != null && types.TryGetValue(unit.StudyTypeID, out var matchedType)
                    ? matchedType
                    : null;
                var classStudent = status?.ClassStudentID != null && classes.TryGetValue(status.ClassStudentID, out var matchedClass)
                    ? matchedClass
                    : null;
                var studyProgram = status?.StudyProgramID != null && programs.TryGetValue(status.StudyProgramID, out var matchedProgram)
                    ? matchedProgram
                    : null;

                return new DetailedStudyUnitScoreDto
                {
                    StudyUnitID = score.StudyUnitID,
                    Mark10 = score.Mark10,
                    Mark4 = score.Mark4,
                    MarkLetter = score.MarkLetter,
                    IsPass = score.IsPass,
                    StudyUnitAlias = unit?.StudyUnitAlias,
                    YearStudy = unit?.YearStudy ?? status?.YearStudy,
                    TermID = unit?.TermID ?? status?.TermID,
                    CurriculumID = unit?.CurriculumID,
                    CurriculumName = curriculum?.CurriculumName,
                    ClassStudentID = status?.ClassStudentID,
                    ClassStudentName = classStudent?.ClassStudentName,
                    StudyProgramID = status?.StudyProgramID,
                    StudyProgramName = studyProgram?.StudyProgramName,
                    StudyTypeID = unit?.StudyTypeID,
                    StudyTypeName = studyType?.StudyTypeName
                };
            }).ToList();
        }
        catch (SqlException ex)
        {
            throw new InvalidOperationException($"Lỗi schema hoặc cột không khớp khi truy vấn điểm chi tiết: {ex.Message}", ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException($"Lỗi ánh xạ dữ liệu khi truy vấn điểm chi tiết: {ex.Message}", ex);
        }
    }

    private static string TermKey(string? yearStudy, string? termId) =>
        $"{yearStudy}\u001f{termId}";

    public async Task<IReadOnlyList<ComponentScoreDto>> GetComponentScoresAsync(
        string studentCode,
        string? yearStudy,
        string? termId)
    {
        var query =
            from score in _db.StudentStudyUnitAssignments.AsNoTracking()
            where score.StudentID == studentCode
            join studyUnit in _db.StudyUnits.AsNoTracking()
                on score.StudyUnitID equals studyUnit.StudyUnitID
            join curriculum in _db.Curriculums.AsNoTracking()
                on studyUnit.CurriculumID equals curriculum.CurriculumID into curriculumJoin
            from curriculum in curriculumJoin.DefaultIfEmpty()
            join assignment in _db.Assignments.AsNoTracking()
                on score.AssignmentID equals assignment.AssignmentID into assignmentJoin
            from assignment in assignmentJoin.DefaultIfEmpty()
            join term in _db.Terms.AsNoTracking()
                on new { studyUnit.YearStudy, studyUnit.TermID }
                equals new { term.YearStudy, term.TermID } into termJoin
            from term in termJoin.DefaultIfEmpty()
            where (yearStudy == null || studyUnit.YearStudy == yearStudy)
                && (termId == null || studyUnit.TermID == termId)
            orderby studyUnit.YearStudy, term.OrderTerm, curriculum.CurriculumName, assignment.AssignmentName
            select new ComponentScoreDto
            {
                StudentID = score.StudentID,
                YearStudy = studyUnit.YearStudy,
                TermID = studyUnit.TermID,
                StudyUnitID = score.StudyUnitID,
                ScheduleStudyUnitID = score.ScheduleStudyUnitID,
                CurriculumID = studyUnit.CurriculumID,
                CurriculumName = curriculum.CurriculumName,
                AssignmentID = score.AssignmentID,
                AssignmentName = assignment.AssignmentName,
                Abbreviation = assignment.Abbreviation,
                FirstMark = score.FirstMark,
                SecondMark = score.SecondMark,
                UpdateDate = score.UpdateDate
            };

        return await query.ToListAsync();
    }
}
