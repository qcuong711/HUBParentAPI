using System.Data;
using System.Data.Common;
using Api.Application;
using Api.Application.Dtos;
using Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Api.Infrastructure.Services;

public class StudentQueryService : IStudentQueryService
{
    private const string DirectoryStatusCtes = """
        WarningStatus AS
        (
            SELECT result.StudentID,
                   result.YearStudy,
                   result.TermID,
                   result.StudyStatusID,
                   result.IsFail,
                   result.NumberOfCreditsFails,
                   result.UpdateDate
            FROM dbo.psc_StudentRegulationResult result WITH (NOLOCK)
        ),
        CurrentStatusRanked AS
        (
            SELECT studentStatus.StudentID,
                   studentStatus.YearStudy,
                   studentStatus.TermID,
                   studentStatus.StudyStatusID,
                   studentStatus.UpdateDate,
                   ROW_NUMBER() OVER
                   (
                       PARTITION BY studentStatus.StudentID
                       ORDER BY studentStatus.YearStudy DESC,
                                term.OrderTerm DESC,
                                studentStatus.UpdateDate DESC
                   ) AS CurrentStatusRank
            FROM dbo.psc_StudentStudyStatus studentStatus WITH (NOLOCK)
            LEFT JOIN dbo.psc_Terms term WITH (NOLOCK)
                ON term.YearStudy = studentStatus.YearStudy
               AND term.TermID = studentStatus.TermID
        ),
        CurrentStatus AS
        (
            SELECT currentStatus.StudentID,
                   currentStatus.YearStudy,
                   currentStatus.TermID,
                   currentStatus.StudyStatusID,
                   CAST(NULL AS bit) AS IsFail,
                   CAST(NULL AS int) AS NumberOfCreditsFails,
                   currentStatus.UpdateDate
            FROM CurrentStatusRanked currentStatus
            WHERE currentStatus.CurrentStatusRank = 1
              AND NOT EXISTS
              (
                  SELECT 1
                  FROM WarningStatus warning
                  WHERE warning.StudentID = currentStatus.StudentID
                    AND ISNULL(warning.YearStudy, '') = ISNULL(currentStatus.YearStudy, '')
                    AND ISNULL(warning.TermID, '') = ISNULL(currentStatus.TermID, '')
                    AND ISNULL(warning.StudyStatusID, '') = ISNULL(currentStatus.StudyStatusID, '')
              )
        ),
        StatusCandidates AS
        (
            SELECT warning.StudentID,
                   warning.YearStudy,
                   warning.TermID,
                   warning.StudyStatusID,
                   warning.IsFail,
                   warning.NumberOfCreditsFails,
                   warning.UpdateDate
            FROM WarningStatus warning
            UNION ALL
            SELECT currentStatus.StudentID,
                   currentStatus.YearStudy,
                   currentStatus.TermID,
                   currentStatus.StudyStatusID,
                   currentStatus.IsFail,
                   currentStatus.NumberOfCreditsFails,
                   currentStatus.UpdateDate
            FROM CurrentStatus currentStatus
        ),
        StatusCandidatesWithWarnings AS
        (
            SELECT candidate.*,
                   MAX(CASE WHEN candidate.IsFail = 1 THEN 1 ELSE 0 END)
                       OVER (PARTITION BY candidate.StudentID) AS HasWarning
            FROM StatusCandidates candidate
        ),
        RankedStatuses AS
        (
            SELECT candidate.*,
                   ROW_NUMBER() OVER
                   (
                       PARTITION BY candidate.StudentID
                       ORDER BY
                           CASE
                               WHEN candidate.HasWarning = 1 AND candidate.IsFail = 1 THEN 0
                               WHEN candidate.HasWarning = 1 THEN 1
                               ELSE 0
                           END,
                           CASE WHEN candidate.HasWarning = 1 THEN candidate.YearStudy END DESC,
                           CASE WHEN candidate.HasWarning = 1 THEN candidate.TermID END DESC,
                           candidate.UpdateDate DESC
                   ) AS StatusRank
            FROM StatusCandidatesWithWarnings candidate
        )
        """;

    private const string DirectoryLatestAveragesCte = """
        LatestAverages AS
        (
            SELECT average.StudentID,
                   COALESCE(average.AverageGatherScore10, average.AverageScore10) AS AverageGatherScore10,
                   COALESCE(average.AverageGatherScore4, average.AverageScore4) AS AverageGatherScore4,
                   ROW_NUMBER() OVER
                   (
                       PARTITION BY average.StudentID
                       ORDER BY average.UpdateDate DESC
                   ) AS AverageRank
            FROM dbo.psc_StudentAverageScores average WITH (NOLOCK)
        )
        """;

    private readonly AppDbContext _db;

    public StudentQueryService(AppDbContext db)
    {
        _db = db;
    }

    public async Task<bool> IsParentPhoneMatchAsync(
        string studentCode,
        string phone,
        CancellationToken cancellationToken)
    {
        var normalizedPhone = NormalizePhone(phone);
        if (normalizedPhone.Length < 9) return false;

        const string sql = """
            SELECT info.DiDongCha AS FatherMobilePhone,
                   info.DiDongMe AS MotherMobilePhone
            FROM dbo.psc_Students student WITH (NOLOCK)
            LEFT JOIN dbo.psc_StudentInfo info WITH (NOLOCK)
                ON info.StudentID = student.StudentID
            WHERE student.StudentID = @StudentID;
            """;

        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 30;
            AddDirectoryParameter(
                command,
                "@StudentID",
                studentCode.Trim(),
                DbType.String,
                20);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return false;

            return normalizedPhone == NormalizePhone(ReadString(reader, "FatherMobilePhone"))
                || normalizedPhone == NormalizePhone(ReadString(reader, "MotherMobilePhone"));
        }
        finally
        {
            if (shouldClose && connection.State == ConnectionState.Open)
            {
                await connection.CloseAsync();
            }
        }
    }

    public async Task<StudentDirectoryPageDto> GetDirectoryAsync(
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
        CancellationToken cancellationToken)
    {
        if (view == "identity")
        {
            return await GetIdentityDirectoryAsync(search, page, pageSize, cancellationToken);
        }

        if (view == "personal")
        {
            return await GetPersonalDirectoryAsync(
                search,
                page,
                pageSize,
                hasParentPhone,
                hasAcademicResults,
                studyStatusId,
                yearStudies,
                cancellationToken);
        }

        return await GetAcademicDirectoryAsync(
            search,
            page,
            pageSize,
            debtFilter,
            hasAcademicResults,
            studyStatusId,
            yearStudies,
            sortBy,
            cancellationToken);
    }

    private async Task<StudentDirectoryPageDto> GetAcademicDirectoryAsync(
        string? search,
        int page,
        int pageSize,
        string debtFilter,
        bool hasAcademicResults,
        string? studyStatusId,
        IReadOnlyList<string> yearStudies,
        string sortBy,
        CancellationToken cancellationToken)
    {
        var sql = $"""
            WITH DebtTotals AS
            (
                SELECT debt.StudentId AS StudentID,
                       SUM(debt.SumAmountCurr - ISNULL(debt.SumPaidAmount, 0)
                           - ISNULL(debt.SumPaidLeft, 0) - ISNULL(debt.SumAmountEx, 0)
                           - ISNULL(debt.SumAmountExDiff, 0)) AS OutstandingDebtAmount
                FROM [AccountsFee].[dbo].[tblTransactionDebts] debt WITH (NOLOCK)
                INNER JOIN [AccountsFee].[dbo].[tblFeeDetailTypes] feeType WITH (NOLOCK)
                    ON feeType.FeeDetailTypeID = debt.FeeDetailTypeID
                   AND ISNULL(feeType.LePhiNgoaiTruong, 0) = 0
                WHERE debt.Locked <> 1
                  AND ISNULL(debt.SumAmountCurr, 0) - ISNULL(debt.SumPaidAmount, 0)
                      - ISNULL(debt.SumPaidLeft, 0) - ISNULL(debt.SumAmountEx, 0)
                      - ISNULL(debt.SumAmountExDiff, 0) > 0
                GROUP BY debt.StudentId
            ),
            {DirectoryLatestAveragesCte},
            {DirectoryStatusCtes},
            DirectorySummary AS
            (
                SELECT student.StudentID,
                       student.LastName,
                       student.MiddleName,
                       student.FirstName,
                       COALESCE(debt.OutstandingDebtAmount, 0) AS OutstandingDebtAmount,
                       average.AverageGatherScore10,
                       average.AverageGatherScore4,
                       CASE
                           WHEN average.AverageGatherScore10 IS NOT NULL
                                OR average.AverageGatherScore4 IS NOT NULL
                           THEN CAST(1 AS bit)
                           ELSE CAST(0 AS bit)
                       END AS HasAcademicResults,
                       status.StudyStatusID,
                       studyStatus.StudyStatusName,
                       status.IsFail,
                       status.YearStudy AS StatusYearStudy,
                       status.TermID AS StatusTermID,
                       status.NumberOfCreditsFails,
                       status.UpdateDate AS AcademicUpdatedAt
                FROM dbo.psc_Students student WITH (NOLOCK)
                LEFT JOIN DebtTotals debt ON debt.StudentID = student.StudentID
                LEFT JOIN LatestAverages average
                    ON average.StudentID = student.StudentID
                   AND average.AverageRank = 1
                LEFT JOIN RankedStatuses status
                    ON status.StudentID = student.StudentID
                   AND status.StatusRank = 1
                LEFT JOIN dbo.psc_StudyStatus studyStatus WITH (NOLOCK)
                    ON studyStatus.StudyStatusID = status.StudyStatusID
            ),
            RankedDirectory AS
            (
                SELECT directory.*,
                       CASE
                           WHEN directory.AverageGatherScore10 IS NOT NULL THEN
                               CASE
                                   WHEN directory.AverageGatherScore10 >= 8.0 THEN 4
                                   WHEN directory.AverageGatherScore10 >= 6.5 THEN 3
                                   WHEN directory.AverageGatherScore10 >= 5.0 THEN 2
                                   ELSE 1
                               END
                           WHEN directory.AverageGatherScore4 IS NOT NULL THEN
                               CASE
                                   WHEN directory.AverageGatherScore4 >= 3.6 THEN 4
                                   WHEN directory.AverageGatherScore4 >= 2.5 THEN 3
                                   WHEN directory.AverageGatherScore4 >= 2.0 THEN 2
                                   ELSE 1
                               END
                           ELSE 0
                       END AS AcademicRank
                FROM DirectorySummary directory
            ),
            FilteredDirectory AS
            (
                SELECT directory.*
                FROM RankedDirectory directory
                WHERE
                    (
                        @Search IS NULL
                        OR directory.StudentID LIKE @Search
                        OR directory.LastName LIKE @Search
                        OR directory.MiddleName LIKE @Search
                        OR directory.FirstName LIKE @Search
                    )
                    AND
                    (
                        @DebtFilter = 'all'
                        OR (@DebtFilter = 'owing' AND directory.OutstandingDebtAmount > 0)
                        OR (@DebtFilter = 'clear' AND directory.OutstandingDebtAmount = 0)
                    )
                    AND (@StudyStatusID IS NULL OR directory.StudyStatusID = @StudyStatusID)
                    AND (@HasAcademicResults = 0 OR directory.HasAcademicResults = 1)
                    AND {BuildYearStudyPredicate("directory.StatusYearStudy", yearStudies)}
            )
            SELECT directory.StudentID,
                   directory.LastName,
                   directory.MiddleName,
                   directory.FirstName,
                   directory.OutstandingDebtAmount,
                   directory.AverageGatherScore10,
                   directory.AverageGatherScore4,
                   directory.HasAcademicResults,
                   directory.StudyStatusID,
                   directory.StudyStatusName,
                   directory.IsFail,
                   directory.StatusYearStudy,
                   directory.StatusTermID,
                   directory.NumberOfCreditsFails,
                   directory.AcademicUpdatedAt,
                   COUNT(*) OVER () AS Total
            FROM FilteredDirectory directory
            ORDER BY
                CASE WHEN @SortBy = 'debt' THEN directory.OutstandingDebtAmount END DESC,
                CASE WHEN @SortBy = 'academic' THEN directory.AcademicRank END DESC,
                directory.StudentID
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
            """;

        var term = search?.Trim();
        var pattern = string.IsNullOrEmpty(term)
            ? null
            : $"%{EscapeLikePattern(term)}%";
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(cancellationToken);
        }

        var items = new List<StudentDirectoryItemDto>();
        var total = 0;
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 60;
            AddDirectoryParameter(command, "@Search", pattern, DbType.String, 302);
            AddDirectoryParameter(command, "@DebtFilter", debtFilter, DbType.String, 10);
            AddDirectoryParameter(command, "@StudyStatusID", studyStatusId, DbType.String, 20);
            AddDirectoryParameter(command, "@HasAcademicResults", hasAcademicResults, DbType.Boolean);
            AddYearStudyParameters(command, yearStudies);
            AddDirectoryParameter(command, "@SortBy", sortBy, DbType.String, 20);
            AddDirectoryParameter(command, "@Offset", (page - 1) * pageSize, DbType.Int32);
            AddDirectoryParameter(command, "@PageSize", pageSize, DbType.Int32);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                total = ReadInt32(reader, "Total");
                if (reader.IsDBNull(reader.GetOrdinal("StudentID")))
                {
                    continue;
                }

                var lastName = ReadString(reader, "LastName");
                var middleName = ReadString(reader, "MiddleName");
                var firstName = ReadString(reader, "FirstName");
                items.Add(new StudentDirectoryItemDto
                {
                    StudentID = ReadString(reader, "StudentID")!,
                    FullName = JoinName(lastName, middleName, firstName),
                    OutstandingDebtAmount = ReadDecimal(reader, "OutstandingDebtAmount"),
                    AverageGatherScore10 = ReadNullableDecimal(reader, "AverageGatherScore10"),
                    AverageGatherScore4 = ReadNullableDecimal(reader, "AverageGatherScore4"),
                    HasAcademicResults = ReadNullableBoolean(reader, "HasAcademicResults") ?? false,
                    StudyStatusID = ReadString(reader, "StudyStatusID"),
                    StudyStatusName = ReadString(reader, "StudyStatusName"),
                    IsFail = ReadNullableBoolean(reader, "IsFail"),
                    StatusYearStudy = ReadString(reader, "StatusYearStudy"),
                    StatusTermID = ReadString(reader, "StatusTermID"),
                    NumberOfCreditsFails = ReadNullableInt32(reader, "NumberOfCreditsFails"),
                    AcademicUpdatedAt = ReadNullableDateTime(reader, "AcademicUpdatedAt")
                });
            }
        }
        finally
        {
            if (shouldClose && connection.State == ConnectionState.Open)
            {
                await connection.CloseAsync();
            }
        }

        var studyStatusOptions = await GetStudyStatusOptionsAsync(cancellationToken);
        var yearStudyOptions = await GetYearStudyOptionsAsync(cancellationToken);

        return new StudentDirectoryPageDto
        {
            Items = items,
            StudyStatusOptions = studyStatusOptions,
            YearStudyOptions = yearStudyOptions,
            Page = page,
            PageSize = pageSize,
            Total = total,
            TotalPages = (int)Math.Ceiling(total / (double)pageSize)
        };
    }

    private async Task<StudentDirectoryPageDto> GetIdentityDirectoryAsync(
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT student.StudentID,
                   student.LastName,
                   student.MiddleName,
                   student.FirstName,
                   COUNT(*) OVER () AS Total
            FROM dbo.psc_Students student WITH (NOLOCK)
            WHERE @Search IS NULL
               OR student.StudentID LIKE @Search
               OR student.LastName LIKE @Search
               OR student.MiddleName LIKE @Search
               OR student.FirstName LIKE @Search
            ORDER BY student.StudentID
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
            """;

        var (items, total) = await ExecuteBasicDirectoryQueryAsync(
            sql,
            search,
            page,
            pageSize,
            reader => new StudentDirectoryItemDto
            {
                StudentID = ReadString(reader, "StudentID")!,
                FullName = JoinName(
                    ReadString(reader, "LastName"),
                    ReadString(reader, "MiddleName"),
                    ReadString(reader, "FirstName"))
            },
            cancellationToken);

        return CreateDirectoryPage(items, [], [], page, pageSize, total);
    }

    private async Task<StudentDirectoryPageDto> GetPersonalDirectoryAsync(
        string? search,
        int page,
        int pageSize,
        bool hasParentPhone,
        bool hasAcademicResults,
        string? studyStatusId,
        IReadOnlyList<string> yearStudies,
        CancellationToken cancellationToken)
    {
        var sql = $"""
            WITH {DirectoryLatestAveragesCte},
            {DirectoryStatusCtes},
            PersonalDirectory AS
            (
                SELECT student.StudentID,
                   student.LastName,
                   student.MiddleName,
                   student.FirstName,
                   student.BirthDay,
                   student.Gender,
                   student.BirthPlace,
                   student.PermanentResidence,
                   info.MobilePhone,
                   info.Email,
                   info.ContactAddress,
                   info.FatherName,
                   info.DiDongCha AS FatherMobilePhone,
                   info.MotherName,
                   info.DiDongMe AS MotherMobilePhone,
                   info.ContactPersonName,
                   info.ContactPersonPhone,
                   info.ContactPersonAdd AS ContactPersonAddress,
                   status.StudyStatusID,
                   studyStatus.StudyStatusName,
                   status.IsFail,
                   status.YearStudy AS StatusYearStudy,
                   status.TermID AS StatusTermID,
                   CASE
                       WHEN average.AverageGatherScore10 IS NOT NULL
                            OR average.AverageGatherScore4 IS NOT NULL
                       THEN CAST(1 AS bit)
                       ELSE CAST(0 AS bit)
                   END AS HasAcademicResults
                FROM dbo.psc_Students student WITH (NOLOCK)
                LEFT JOIN dbo.psc_StudentInfo info WITH (NOLOCK)
                    ON info.StudentID = student.StudentID
                LEFT JOIN RankedStatuses status
                    ON status.StudentID = student.StudentID
                   AND status.StatusRank = 1
                LEFT JOIN dbo.psc_StudyStatus studyStatus WITH (NOLOCK)
                    ON studyStatus.StudyStatusID = status.StudyStatusID
                LEFT JOIN LatestAverages average
                    ON average.StudentID = student.StudentID
                   AND average.AverageRank = 1
                WHERE
                    (
                        @Search IS NULL
                        OR student.StudentID LIKE @Search
                        OR student.LastName LIKE @Search
                        OR student.MiddleName LIKE @Search
                        OR student.FirstName LIKE @Search
                    )
                    AND
                    (
                        @HasParentPhone = 0
                        OR NULLIF(LTRIM(RTRIM(info.DiDongCha)), '') IS NOT NULL
                        OR NULLIF(LTRIM(RTRIM(info.DiDongMe)), '') IS NOT NULL
                    )
                    AND (@StudyStatusID IS NULL OR status.StudyStatusID = @StudyStatusID)
                    AND
                    (
                        @HasAcademicResults = 0
                        OR average.AverageGatherScore10 IS NOT NULL
                        OR average.AverageGatherScore4 IS NOT NULL
                    )
                    AND {BuildYearStudyPredicate("status.YearStudy", yearStudies)}
            )
            SELECT directory.*,
                   COUNT(*) OVER () AS Total
            FROM PersonalDirectory directory
            ORDER BY directory.StudentID
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
            """;

        var (items, total) = await ExecuteBasicDirectoryQueryAsync(
            sql,
            search,
            page,
            pageSize,
            reader => new StudentDirectoryItemDto
            {
                StudentID = ReadString(reader, "StudentID")!,
                FullName = JoinName(
                    ReadString(reader, "LastName"),
                    ReadString(reader, "MiddleName"),
                    ReadString(reader, "FirstName")),
                BirthDay = ReadString(reader, "BirthDay"),
                Gender = ReadNullableBoolean(reader, "Gender"),
                BirthPlace = ReadString(reader, "BirthPlace"),
                PermanentResidence = ReadString(reader, "PermanentResidence"),
                MobilePhone = ReadString(reader, "MobilePhone"),
                Email = ReadString(reader, "Email"),
                ContactAddress = ReadString(reader, "ContactAddress"),
                FatherName = ReadString(reader, "FatherName"),
                FatherMobilePhone = ReadString(reader, "FatherMobilePhone"),
                MotherName = ReadString(reader, "MotherName"),
                MotherMobilePhone = ReadString(reader, "MotherMobilePhone"),
                ContactPersonName = ReadString(reader, "ContactPersonName"),
                ContactPersonPhone = ReadString(reader, "ContactPersonPhone"),
                ContactPersonAddress = ReadString(reader, "ContactPersonAddress"),
                StudyStatusID = ReadString(reader, "StudyStatusID"),
                StudyStatusName = ReadString(reader, "StudyStatusName"),
                IsFail = ReadNullableBoolean(reader, "IsFail"),
                StatusYearStudy = ReadString(reader, "StatusYearStudy"),
                StatusTermID = ReadString(reader, "StatusTermID"),
                HasAcademicResults = ReadNullableBoolean(reader, "HasAcademicResults") ?? false
            },
            cancellationToken,
            hasParentPhone,
            hasAcademicResults,
            studyStatusId,
            includeStudyStatusFilter: true,
            yearStudies: yearStudies,
            includeYearStudyFilter: true);

        var studyStatusOptions = await GetStudyStatusOptionsAsync(cancellationToken);
        var yearStudyOptions = await GetYearStudyOptionsAsync(cancellationToken);
        return CreateDirectoryPage(
            items,
            studyStatusOptions,
            yearStudyOptions,
            page,
            pageSize,
            total);
    }

    private async Task<(List<StudentDirectoryItemDto> Items, int Total)>
        ExecuteBasicDirectoryQueryAsync(
            string sql,
            string? search,
            int page,
            int pageSize,
            Func<DbDataReader, StudentDirectoryItemDto> map,
            CancellationToken cancellationToken,
            bool? hasParentPhone = null,
            bool? hasAcademicResults = null,
            string? studyStatusId = null,
            bool includeStudyStatusFilter = false,
            IReadOnlyList<string>? yearStudies = null,
            bool includeYearStudyFilter = false)
    {
        var term = search?.Trim();
        var pattern = string.IsNullOrEmpty(term)
            ? null
            : $"%{EscapeLikePattern(term)}%";
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(cancellationToken);
        }

        var items = new List<StudentDirectoryItemDto>();
        var total = 0;
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 60;
            AddDirectoryParameter(command, "@Search", pattern, DbType.String, 302);
            AddDirectoryParameter(command, "@Offset", (page - 1) * pageSize, DbType.Int32);
            AddDirectoryParameter(command, "@PageSize", pageSize, DbType.Int32);
            if (hasParentPhone.HasValue)
            {
                AddDirectoryParameter(
                    command,
                    "@HasParentPhone",
                    hasParentPhone.Value,
                    DbType.Boolean);
            }
            if (hasAcademicResults.HasValue)
            {
                AddDirectoryParameter(
                    command,
                    "@HasAcademicResults",
                    hasAcademicResults.Value,
                    DbType.Boolean);
            }
            if (includeStudyStatusFilter)
            {
                AddDirectoryParameter(
                    command,
                    "@StudyStatusID",
                    studyStatusId,
                    DbType.String,
                    20);
            }
            if (includeYearStudyFilter)
            {
                AddYearStudyParameters(command, yearStudies ?? []);
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                total = ReadInt32(reader, "Total");
                if (!reader.IsDBNull(reader.GetOrdinal("StudentID")))
                {
                    items.Add(map(reader));
                }
            }
        }
        finally
        {
            if (shouldClose && connection.State == ConnectionState.Open)
            {
                await connection.CloseAsync();
            }
        }

        return (items, total);
    }

    private static StudentDirectoryPageDto CreateDirectoryPage(
        IReadOnlyList<StudentDirectoryItemDto> items,
        IReadOnlyList<StudentDirectoryStatusOptionDto> studyStatusOptions,
        IReadOnlyList<string> yearStudyOptions,
        int page,
        int pageSize,
        int total)
    {
        return new StudentDirectoryPageDto
        {
            Items = items,
            StudyStatusOptions = studyStatusOptions,
            YearStudyOptions = yearStudyOptions,
            Page = page,
            PageSize = pageSize,
            Total = total,
            TotalPages = (int)Math.Ceiling(total / (double)pageSize)
        };
    }

    private Task<List<StudentDirectoryStatusOptionDto>> GetStudyStatusOptionsAsync(
        CancellationToken cancellationToken)
    {
        return _db.StudyStatuses.AsNoTracking()
            .OrderBy(status => status.StudyStatusName)
            .Select(status => new StudentDirectoryStatusOptionDto
            {
                StudyStatusID = status.StudyStatusID,
                StudyStatusName = status.StudyStatusName
            })
            .ToListAsync(cancellationToken);
    }

    private Task<List<string>> GetYearStudyOptionsAsync(
        CancellationToken cancellationToken)
    {
        return _db.Terms.AsNoTracking()
            .Select(term => term.YearStudy)
            .Distinct()
            .OrderByDescending(yearStudy => yearStudy)
            .ToListAsync(cancellationToken);
    }

    public async Task<StudentRegistrationsDto> GetRegistrationsAsync(
        string studentCode,
        string? yearStudy,
        string? termId)
    {
        var items = await (
            from registration in _db.StudentScheduleStudyUnits.AsNoTracking()
            where registration.StudentID == studentCode
            join scheduledUnit in _db.ScheduleStudyUnits.AsNoTracking()
                on registration.ScheduleStudyUnitID equals scheduledUnit.ScheduleStudyUnitID
            join studyUnit in _db.StudyUnits.AsNoTracking()
                on scheduledUnit.StudyUnitID equals studyUnit.StudyUnitID
            join curriculum in _db.Curriculums.AsNoTracking()
                on studyUnit.CurriculumID equals curriculum.CurriculumID
            join term in _db.Terms.AsNoTracking()
                on new { studyUnit.YearStudy, studyUnit.TermID }
                equals new { term.YearStudy, term.TermID } into termJoin
            from term in termJoin.DefaultIfEmpty()
            where (yearStudy == null || studyUnit.YearStudy == yearStudy)
                && (termId == null || studyUnit.TermID == termId)
            orderby studyUnit.YearStudy, term.OrderTerm, curriculum.CurriculumName
            select new RegisteredCourseDto
            {
                ScheduleStudyUnitID = scheduledUnit.ScheduleStudyUnitID,
                ScheduleStudyUnitAlias = scheduledUnit.ScheduleStudyUnitAlias,
                StudyUnitID = studyUnit.StudyUnitID,
                StudyUnitAlias = studyUnit.StudyUnitAlias,
                CurriculumID = curriculum.CurriculumID,
                CurriculumName = curriculum.CurriculumName,
                Credits = curriculum.Credits,
                TheoryCredits = curriculum.TheoryCredits,
                PracticeCredits = curriculum.PracticeCredits,
                StartDate = scheduledUnit.StartDate,
                EndDate = scheduledUnit.EndDate,
                Status = registration.RegistStatus ?? (int?)scheduledUnit.Status,
                YearStudy = studyUnit.YearStudy,
                TermID = studyUnit.TermID
            })
            .ToListAsync();

        var distinctItems = items
            .GroupBy(x => x.ScheduleStudyUnitID, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First())
            .ToList();

        return new StudentRegistrationsDto
        {
            StudentID = studentCode,
            YearStudy = yearStudy,
            TermID = termId,
            TotalCourses = distinctItems.Count,
            TotalCredits = distinctItems.Sum(x => x.Credits),
            Items = distinctItems
        };
    }

    public async Task<IReadOnlyList<StudentProgramDto>> GetProgramsAsync(string studentCode)
    {
        return await (
            from studentProgram in _db.StudentStudyPrograms.AsNoTracking()
            where studentProgram.StudentID == studentCode
            join program in _db.StudyPrograms.AsNoTracking()
                on studentProgram.StudyProgramID equals program.StudyProgramID
            join major in _db.Ologies.AsNoTracking()
                on program.OlogyID equals major.OlogyID into majorJoin
            from major in majorJoin.DefaultIfEmpty()
            join parentMajor in _db.Ologies.AsNoTracking()
                on major.ParentMajorID equals parentMajor.OlogyID into parentMajorJoin
            from parentMajor in parentMajorJoin.DefaultIfEmpty()
            orderby studentProgram.UpdateDate descending, program.StudyProgramName
            select new StudentProgramDto
            {
                StudentID = studentProgram.StudentID,
                StudyProgramID = studentProgram.StudyProgramID,
                StudyProgramName = program.StudyProgramName,
                MajorID = parentMajor != null && parentMajor.OlogyID != major.OlogyID
                    ? parentMajor.OlogyID
                    : program.OlogyID,
                MajorName = parentMajor != null && parentMajor.OlogyID != major.OlogyID
                    ? parentMajor.OlogyName
                    : major.OlogyName,
                SpecializationID = parentMajor != null && parentMajor.OlogyID != major.OlogyID
                    ? major.OlogyID
                    : null,
                SpecializationName = parentMajor != null && parentMajor.OlogyID != major.OlogyID
                    ? major.OlogyName
                    : null,
                ProgramType = studentProgram.Type,
                StudyStatus = studentProgram.StudyStatus,
                UpdateDate = studentProgram.UpdateDate
            })
            .ToListAsync();
    }

    public async Task<IReadOnlyList<StudentStudyStatusDto>> GetStudyStatusesAsync(
        string studentCode,
        string? yearStudy,
        string? termId)
    {
        var warningRows = await _db.StudentRegulationResults.AsNoTracking()
            .Where(x => x.StudentID == studentCode
                && (yearStudy == null || x.YearStudy == yearStudy)
                && (termId == null || x.TermID == termId))
            .ToListAsync();
        var currentRows = await _db.StudentStudyStatuses.AsNoTracking()
            .Where(x => x.StudentID == studentCode
                && (yearStudy == null || x.YearStudy == yearStudy)
                && (termId == null || x.TermID == termId))
            .ToListAsync();

        var statusIds = warningRows.Select(x => x.StudyStatusID)
            .Concat(currentRows.Select(x => x.StudyStatusID))
            .Where(x => x != null)
            .Select(x => x!)
            .Distinct()
            .ToArray();
        var statusNames = await _db.StudyStatuses.AsNoTracking()
            .Where(x => statusIds.Contains(x.StudyStatusID))
            .ToDictionaryAsync(x => x.StudyStatusID, x => x.StudyStatusName, StringComparer.OrdinalIgnoreCase);

        var yearStudies = warningRows.Select(x => x.YearStudy)
            .Concat(currentRows.Select(x => x.YearStudy))
            .Distinct()
            .ToArray();
        var termIds = warningRows.Select(x => x.TermID)
            .Concat(currentRows.Select(x => x.TermID))
            .Distinct()
            .ToArray();
        var terms = await _db.Terms.AsNoTracking()
            .Where(x => yearStudies.Contains(x.YearStudy) && termIds.Contains(x.TermID))
            .ToListAsync();
        var termOrders = terms.ToDictionary(x => $"{x.YearStudy}\u001f{x.TermID}", x => x.OrderTerm);

        var warningHistory = warningRows
            .Select(result => new StudentStudyStatusDto
            {
                StudentID = result.StudentID,
                YearStudy = result.YearStudy,
                TermID = result.TermID,
                WarningForYearStudy = result.YearStudy,
                WarningForTermID = result.TermID,
                EvaluatedAt = result.UpdateDate,
                StudyProgramID = result.StudyProgramID,
                ClassStudentID = result.ClassStudentID,
                StudyStatusID = result.StudyStatusID,
                StudyStatusName = result.StudyStatusID != null && statusNames.TryGetValue(result.StudyStatusID, out var warningName)
                    ? warningName
                    : null,
                IsFail = result.IsFail,
                Result = result.Result,
                Note = result.Note,
                Credits = result.Credits,
                GatherCredits = result.GatherCredits,
                AverageScore = result.AverageScore,
                AverageGatherScore = result.AverageGatherScore,
                NumberOfCreditsFails = result.NumberOfCreditsFails,
                UpdateDate = result.UpdateDate
            })
            .OrderByDescending(x => x.YearStudy)
            .ThenByDescending(x => termOrders.GetValueOrDefault($"{x.YearStudy}\u001f{x.TermID}"))
            .ThenByDescending(x => x.UpdateDate)
            .ToList();

        var currentStatus = currentRows
            .Select(studentStatus => new StudentStudyStatusDto
            {
                StudentID = studentStatus.StudentID,
                YearStudy = studentStatus.YearStudy,
                TermID = studentStatus.TermID,
                StudyProgramID = studentStatus.StudyProgramID,
                ClassStudentID = studentStatus.ClassStudentID,
                StudyStatusID = studentStatus.StudyStatusID,
                StudyStatusName = studentStatus.StudyStatusID != null && statusNames.TryGetValue(studentStatus.StudyStatusID, out var currentName)
                    ? currentName
                    : null,
                UpdateDate = studentStatus.UpdateDate
            })
            .OrderByDescending(x => x.YearStudy)
            .ThenByDescending(x => termOrders.GetValueOrDefault($"{x.YearStudy}\u001f{x.TermID}"))
            .ThenByDescending(x => x.UpdateDate)
            .FirstOrDefault();

        if (currentStatus is not null
            && !warningHistory.Any(x =>
                x.YearStudy == currentStatus.YearStudy
                && x.TermID == currentStatus.TermID
                && x.StudyStatusID == currentStatus.StudyStatusID))
        {
            warningHistory.Insert(0, currentStatus);
        }

        return warningHistory;
    }

    public async Task<IReadOnlyList<AdvisorDto>> GetAdvisorsAsync(
        string studentCode,
        string? yearStudy,
        string? termId)
    {
        var studentClass = await (
            from studentStatus in _db.StudentStudyStatuses.AsNoTracking()
            where studentStatus.StudentID == studentCode
                && studentStatus.ClassStudentID != null
                && (yearStudy == null || studentStatus.YearStudy == yearStudy)
                && (termId == null || studentStatus.TermID == termId)
            join term in _db.Terms.AsNoTracking()
                on new { studentStatus.YearStudy, studentStatus.TermID }
                equals new { term.YearStudy, term.TermID } into termJoin
            from term in termJoin.DefaultIfEmpty()
            orderby studentStatus.YearStudy descending, term.OrderTerm descending, studentStatus.UpdateDate descending
            select new
            {
                studentStatus.ClassStudentID
            })
            .FirstOrDefaultAsync();

        if (studentClass?.ClassStudentID is null)
        {
            return [];
        }

        var assignmentsQuery =
            from assignment in _db.ProfessorClassStudents.AsNoTracking()
            where assignment.ClassStudentID == studentClass.ClassStudentID
                && (yearStudy == null || assignment.YearStudy == yearStudy)
                && (termId == null || assignment.TermID == termId)
            join professor in _db.Professors.AsNoTracking()
                on assignment.ProfessorID equals professor.ProfessorID
            join term in _db.Terms.AsNoTracking()
                on new { assignment.YearStudy, assignment.TermID }
                equals new { term.YearStudy, term.TermID } into termJoin
            from term in termJoin.DefaultIfEmpty()
            select new AdvisorRow
            {
                ProfessorID = professor.ProfessorID,
                LastName = professor.LastName,
                MiddleName = professor.MiddleName,
                FirstName = professor.FirstName,
                Email = professor.Email,
                Mobile = professor.MobilePhone,
                YearStudy = assignment.YearStudy,
                TermID = assignment.TermID,
                OrderTerm = term.OrderTerm,
                AssignDate = assignment.AssignDate,
                TrainingGroup = assignment.TrainingGroup
            };

        var rows = await assignmentsQuery.ToListAsync();

        return rows
            .GroupBy(x => x.ProfessorID, StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(x => x.YearStudy)
                .ThenByDescending(x => x.OrderTerm)
                .ThenByDescending(x => x.AssignDate)
                .First())
            .Select(x => new AdvisorDto
            {
                StudentID = studentCode,
                YearStudy = x.YearStudy,
                TermID = x.TermID,
                ClassStudentID = studentClass.ClassStudentID,
                ProfessorID = x.ProfessorID,
                ProfessorName = JoinName(x.LastName, x.MiddleName, x.FirstName),
                Email = x.Email,
                Mobile = x.Mobile,
                AssignDate = x.AssignDate,
                TrainingGroup = x.TrainingGroup
            })
            .OrderBy(x => x.ProfessorName)
            .ToList();
    }

    private static string JoinName(params string?[] parts)
    {
        return string.Join(" ", parts.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));
    }

    private static string EscapeLikePattern(string value)
    {
        return value
            .Replace("[", "[[]", StringComparison.Ordinal)
            .Replace("%", "[%]", StringComparison.Ordinal)
            .Replace("_", "[_]", StringComparison.Ordinal);
    }

    private static string NormalizePhone(string? value)
    {
        var digits = new string(
            (value ?? string.Empty)
                .Where(character => character >= '0' && character <= '9')
                .ToArray());

        if (digits.Length == 14 && digits.StartsWith("00840", StringComparison.Ordinal))
        {
            return $"0{digits[5..]}";
        }
        if (digits.Length == 13 && digits.StartsWith("0084", StringComparison.Ordinal))
        {
            return $"0{digits[4..]}";
        }
        if (digits.Length == 12 && digits.StartsWith("840", StringComparison.Ordinal))
        {
            return $"0{digits[3..]}";
        }
        if (digits.Length == 11 && digits.StartsWith("84", StringComparison.Ordinal))
        {
            return $"0{digits[2..]}";
        }

        return digits;
    }

    private static string BuildYearStudyPredicate(
        string columnName,
        IReadOnlyList<string> yearStudies)
    {
        return yearStudies.Count == 0
            ? "1 = 1"
            : $"({string.Join(" OR ", yearStudies.Select((_, index) => $"{columnName} = @YearStudy{index}"))})";
    }

    private static void AddYearStudyParameters(
        DbCommand command,
        IReadOnlyList<string> yearStudies)
    {
        for (var index = 0; index < yearStudies.Count; index++)
        {
            AddDirectoryParameter(
                command,
                $"@YearStudy{index}",
                yearStudies[index],
                DbType.String,
                20);
        }
    }

    private static void AddDirectoryParameter(
        DbCommand command,
        string name,
        object? value,
        DbType dbType,
        int? size = null)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        parameter.DbType = dbType;
        if (size.HasValue) parameter.Size = size.Value;
        command.Parameters.Add(parameter);
    }

    private static string? ReadString(DbDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal).Trim();
    }

    private static decimal ReadDecimal(DbDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? 0 : Convert.ToDecimal(reader.GetValue(ordinal));
    }

    private static decimal? ReadNullableDecimal(DbDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : Convert.ToDecimal(reader.GetValue(ordinal));
    }

    private static int ReadInt32(DbDataReader reader, string name)
    {
        return Convert.ToInt32(reader.GetValue(reader.GetOrdinal(name)));
    }

    private static int? ReadNullableInt32(DbDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : Convert.ToInt32(reader.GetValue(ordinal));
    }

    private static bool? ReadNullableBoolean(DbDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : Convert.ToBoolean(reader.GetValue(ordinal));
    }

    private static DateTime? ReadNullableDateTime(DbDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : Convert.ToDateTime(reader.GetValue(ordinal));
    }

    private sealed class AdvisorRow
    {
        public string ProfessorID { get; set; } = default!;
        public string? LastName { get; set; }
        public string? MiddleName { get; set; }
        public string? FirstName { get; set; }
        public string? Email { get; set; }
        public string? Mobile { get; set; }
        public string YearStudy { get; set; } = default!;
        public string TermID { get; set; } = default!;
        public int? OrderTerm { get; set; }
        public DateTime? AssignDate { get; set; }
        public string? TrainingGroup { get; set; }
    }
}
