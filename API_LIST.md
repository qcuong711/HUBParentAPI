# Danh sách API dành cho phụ huynh

Base URL khi chạy local:

```text
http://localhost:5183
```

Swagger UI: `http://localhost:5183/swagger`

## Quy ước chung

- `studentCode` là mã số sinh viên, ví dụ `030837210252`.
- `yearStudy` và `termId` là tham số tùy chọn. Khi không lọc, bỏ hẳn query string thay vì truyền giá trị rỗng.
- Các API thời khóa biểu và lịch thi mặc định lấy học kỳ hiện tại theo `psc_Terms.BeginDate` và `EndDate`.
- Khi không có dữ liệu, API trả `200 OK` với danh sách rỗng `[]`, đối tượng tổng hợp rỗng hoặc `null` tùy endpoint.
- API chạy nội bộ trên server. Riêng endpoint danh bạ sinh viên yêu cầu header
  `Authorization: Bearer <EXTERNAL_API_TOKEN>`; cấu hình cùng một secret cho UIS
  và Hub API. Các endpoint hiện có giữ nguyên quy ước xác thực.

## Danh sách endpoint

| Nhóm | Method | Endpoint | Mô tả |
|------|--------|----------|-------|
| Hệ thống | GET | `/api/health` | Kiểm tra API có đang hoạt động |
| Sinh viên | GET | `/api/students/directory` | Danh bạ theo nhóm hồ sơ, tìm kiếm và phân trang; yêu cầu API key |
| Sinh viên | POST | `/api/students/verify-parent-phone` | Kiểm tra số điện thoại có khớp thông tin cha/mẹ của sinh viên; yêu cầu API key |
| Điểm trung bình | GET | `/api/averages/year/{studentCode}` | Điểm trung bình theo năm học |
| Điểm trung bình | GET | `/api/averages/terms/{studentCode}` | Điểm trung bình tích lũy theo học kỳ |
| Điểm trung bình | GET | `/api/averages/overall/{studentCode}` | Điểm trung bình tích lũy hiện tại |
| Tốt nghiệp | GET | `/api/averages/graduation/{studentCode}` | Tiến độ tín chỉ theo chương trình đào tạo |
| Điểm | GET | `/api/scores/detailed/{studentCode}` | Điểm tổng kết từng học phần |
| Điểm | GET | `/api/scores/components/{studentCode}` | Điểm thành phần; hỗ trợ lọc năm học/học kỳ |
| Sinh viên | GET | `/api/students/registrations/{studentCode}` | Học phần đăng ký và tổng tải tín chỉ |
| Sinh viên | GET | `/api/students/study-status/{studentCode}` | Trạng thái và lịch sử cảnh báo học vụ |
| Sinh viên | GET | `/api/students/advisor/{studentCode}` | Thông tin liên hệ cố vấn học tập |
| Lịch | GET | `/api/schedules/timetable/{studentCode}` | Thời khóa biểu; mặc định học kỳ hiện tại |
| Lịch | GET | `/api/schedules/exams/{studentCode}` | Lịch thi/đồ án; mặc định học kỳ hiện tại |
| Tài chính | GET | `/api/finance/tuition/terms/{studentCode}` | Tổng học phí, đã đóng, miễn giảm và còn nợ theo học kỳ |
| Tài chính | GET | `/api/finance/tuition/courses/{studentCode}` | Chi tiết học phí theo môn hoặc khoản thu gộp theo kỳ |
| Tài chính | GET | `/api/finance/other-fees/{studentCode}` | Các khoản phí khác và trạng thái thanh toán |
| Tài chính | GET | `/api/finance/payments/{studentCode}` | Lịch sử biên lai và số tiền đã thanh toán |
| Tài chính | GET | `/api/finance/debts/{studentCode}` | Danh sách các khoản học phí/lệ phí còn nợ |
| Tài chính | GET | `/api/finance/deadlines/{studentCode}` | Hạn đóng chung và thời gian gia hạn riêng |
| Schema | GET | `/api/schema/psc-tables` | Danh sách bảng PSC phục vụ kiểm tra schema |

Các endpoint có hỗ trợ lọc nhận query string:

```text
?yearStudy=2024-2025&termId=HK01
```

### Danh bạ sinh viên

Hub API gọi danh bạ UIS bằng API key dùng chung được cấu hình qua biến
`EXTERNAL_API_TOKEN` (ở UIS: user secrets hoặc biến môi trường; ở Hub API:
`.env`). Mặc định `view=identity` chỉ trả mã sinh viên và họ tên để tương thích
với các client cũ. `view=personal` trả dữ liệu cá nhân, liên hệ cha mẹ và người
liên hệ khẩn cấp; `view=academic` trả công nợ, GPA và trạng thái học vụ. Cả ba
chế độ hỗ trợ tìm kiếm theo mã/tên và phân trang tối đa 100 sinh viên mỗi lần gọi.

```http
GET http://localhost:5183/api/students/directory?view=personal&page=1&pageSize=20&search=0308&hasParentPhone=true
Authorization: Bearer {{apiKey}}
```

`view=personal` gồm ngày sinh và giới tính từ `psc_Students`, điện thoại/email
sinh viên, địa chỉ, tên và số di động cha/mẹ từ `psc_StudentInfo`. Người liên hệ
khẩn cấp được trả thành trường riêng, không suy diễn thành cha/mẹ. Giá trị ngày
sinh được giữ nguyên theo UIS; trường trống có nghĩa là UIS chưa có dữ liệu.
Tham số `hasParentPhone=true` chỉ lấy sinh viên có số di động cha hoặc mẹ.
Tham số `studyStatusId` lọc theo trạng thái UIS; `yearStudy` lọc theo một hoặc
nhiều năm học ghi nhận (các năm phân cách bằng dấu phẩy). `hasAcademicResults=true`
chỉ lấy sinh viên có điểm trung bình tích lũy hệ 10 hoặc hệ 4 từ UIS. Kết quả
kèm trạng thái và kỳ ghi nhận để người xem có ngữ cảnh.

### Xác minh số điện thoại phụ huynh

Hub API gửi mã sinh viên và số điện thoại hồ sơ phụ huynh đến UIS. UIS đối chiếu
số này với số di động cha hoặc mẹ đã lưu cho đúng mã sinh viên, chuẩn hóa dấu
cách/ký tự phân cách và đầu số Việt Nam tương đương, rồi chỉ trả `true` hoặc
`false` (không trả lại số điện thoại). Hub tự động duyệt liên kết khi kết quả là
`true`; nếu không khớp, liên kết tiếp tục chờ quản trị viên duyệt.

```http
POST http://localhost:5183/api/students/verify-parent-phone
Authorization: Bearer {{apiKey}}
Content-Type: application/json

{
  "studentCode": "030129130084",
  "phone": "0900000000"
}
```

`view=academic` hỗ trợ `debtFilter=all|owing|clear`, `studyStatusId`,
`hasAcademicResults`, `yearStudy` và `sortBy=studentCode|debt|academic`. Công nợ chỉ tính các khoản UIS còn dư được
phân loại nội bộ (`LePhiNgoaiTruong=0`), tương ứng với logic danh sách nợ; không
bao gồm lệ phí ngoài trường. GPA ưu tiên điểm tích lũy hệ 10/hệ 4 UIS trả về.
Trạng thái và cờ cảnh báo luôn đi kèm năm học/học kỳ ghi nhận để tránh hiểu
cảnh báo lịch sử là tình trạng hiện tại.

Mọi chế độ trả `items`, `studyStatusOptions`, `page`, `pageSize`, `total` và
`totalPages`; `studyStatusOptions` và `yearStudyOptions` được trả cho `personal`
và `academic`, còn `identity` không cần các danh mục này.

### Academic-warning source term

Each regulation-result item from `/api/students/study-status/{studentCode}` adds:

- `warningForYearStudy`: academic year whose results caused the warning.
- `warningForTermID`: term whose results caused the warning.
- `evaluatedAt`: time when the academic affairs office evaluated or updated the warning result.

Portal must display the warning term from `warningForYearStudy` and
`warningForTermID`; it must not infer the term from `evaluatedAt` or `updateDate`.
These three fields are `null` for an item that only describes the current study
status and is not an academic-warning result.

Example:

```json
{
  "yearStudy": "2024-2025",
  "termID": "HK01",
  "warningForYearStudy": "2024-2025",
  "warningForTermID": "HK01",
  "evaluatedAt": "2025-03-18T08:04:00"
}
```

## Ví dụ 1: Kiểm tra API

```http
GET http://localhost:5183/api/health
```

Kết quả mong đợi: HTTP `200 OK`.

## Ví dụ 2: Lấy điểm thành phần của một học kỳ

```http
GET http://localhost:5183/api/scores/components/030837210252?yearStudy=2024-2025&termId=HK01
```

Response rút gọn:

```json
[
  {
    "studentID": "030837210252",
    "yearStudy": "2024-2025",
    "termID": "HK01",
    "curriculumName": "Tên học phần",
    "assignmentName": "Điểm thi kết thúc học phần",
    "firstMark": 8.5,
    "secondMark": null
  }
]
```

The detailed study-unit score API returns `isPass` from the course-result data:

- `true`: passed.
- `false`: failed.
- `null`: the result is not available or has not been determined.

## Ví dụ 3: Xem tải học tập

```http
GET http://localhost:5183/api/students/registrations/030837210252?yearStudy=2024-2025&termId=HK01
```

Response rút gọn:

```json
{
  "studentID": "030837210252",
  "yearStudy": "2024-2025",
  "termID": "HK01",
  "totalCourses": 4,
  "totalCredits": 11,
  "items": [
    {
      "curriculumName": "Tên học phần",
      "credits": 3
    }
  ]
}
```

## Ví dụ 4: Xem tiến độ tốt nghiệp

```http
GET http://localhost:5183/api/averages/graduation/030837210252
```

Response rút gọn:

```json
[
  {
    "studyProgramName": "Tên chương trình đào tạo",
    "requiredCredits": 120,
    "completedCredits": 100,
    "remainingCredits": 20,
    "progressPercent": 83.33
  }
]
```

## Ví dụ 5: Thời khóa biểu và lịch thi lịch sử

Nếu gọi không có query string:

```http
GET http://localhost:5183/api/schedules/timetable/030837210252
GET http://localhost:5183/api/schedules/exams/030837210252
```

API lấy học kỳ hiện tại `2025-2026/HK02`. MSSV mẫu không có dữ liệu trong học kỳ này nên response là `[]`.

Để xem học kỳ gần nhất có dữ liệu:

```http
GET http://localhost:5183/api/schedules/timetable/030837210252?yearStudy=2024-2025&termId=HK01
GET http://localhost:5183/api/schedules/exams/030837210252?yearStudy=2024-2025&termId=HK01
```

Với dữ liệu local hiện tại:

- API thời khóa biểu trả 24 buổi học.
- API lịch thi/đồ án trả 4 bản ghi.
- Một số đồ án hoặc thực tập có thể chưa có ngày, giờ hoặc phòng nên các trường tương ứng trả `null`.


## Ví dụ 6: Tổng hợp học phí theo học kỳ

```http
GET http://localhost:5183/api/finance/tuition/terms/030837210252
```

Có thể lọc một học kỳ cụ thể:

```http
GET http://localhost:5183/api/finance/tuition/terms/030837210252?yearStudy=2024-2025&termId=HK01
```

Response rút gọn:

```json
[
  {
    "studentID": "030837210252",
    "yearStudy": "2024-2025",
    "termID": "HK01",
    "tuitionAmount": 5621000,
    "paidAmount": 5621000,
    "offsetAmount": 0,
    "discountAmount": 0,
    "remainingAmount": 0,
    "isFullyPaid": true,
    "paymentStatus": "PAID"
  }
]
```

## Ví dụ 7: Chi tiết học phí từng môn

```http
GET http://localhost:5183/api/finance/tuition/courses/030837210252?yearStudy=2024-2025&termId=HK01
```

- `isTermLevel=false`: khoản học phí xác định được môn/lớp học phần.
- `isTermLevel=true`: khoản thu gộp theo học kỳ, không thể phân bổ chính xác cho từng môn.
- `paymentStatus` có giá trị `PAID` hoặc `OUTSTANDING`.

## Ví dụ 8: Các khoản phí khác

```http
GET http://localhost:5183/api/finance/other-fees/030837210252
```

Kết quả gồm loại phí, số phải thu, đã đóng, miễn giảm, cấn trừ và còn nợ.

## Ví dụ 9: Lịch sử thanh toán

```http
GET http://localhost:5183/api/finance/payments/030837210252?yearStudy=2024-2025
```

API chỉ trả biên lai hợp lệ, tự loại biên lai đã hủy, đã rút hoặc thuộc nhóm nghiệp vụ không phải khoản thu thông thường.

## Ví dụ 10: Các khoản còn nợ

```http
GET http://localhost:5183/api/finance/debts/010121160003
```

- `isTuition=true`: học phí.
- `isTuition=false`: lệ phí hoặc khoản phí khác.
- Nếu sinh viên không còn nợ, API trả `[]`.

## Ví dụ 11: Hạn đóng và gia hạn

```http
GET http://localhost:5183/api/finance/deadlines/030126100558?yearStudy=2016-2017&termId=HK01
```

- `originalDeadline`: hạn đóng ban đầu.
- `extensionEndDate`: hạn gia hạn riêng của sinh viên, nếu có.
- `effectiveDeadline`: hạn cuối thực tế sau khi áp dụng gia hạn.
- `isOverdue`: đã quá hạn tại thời điểm gọi API hay chưa.

## Ví dụ 12: Chuẩn đầu ra của sinh viên

```http
GET http://localhost:5183/api/students/graduation-standards/030139230019
```

Response rút gọn:

```json
{
  "studentID": "030139230019",
  "studyProgramID": "K39DH5234020105",
  "criteriaConfigured": true,
  "standards": [
    {
      "code": "NN",
      "name": "Ngoại ngữ",
      "required": true,
      "achieved": false,
      "status": "notAchieved",
      "evidenceSources": []
    }
  ]
}
```

Các giá trị `status`:

- `achieved`: chuẩn bắt buộc và đã có dữ liệu chứng minh đạt.
- `notAchieved`: chuẩn bắt buộc nhưng chưa có dữ liệu chứng minh đạt.
- `notRequired`: chương trình không yêu cầu chuẩn này.
- `notConfigured`: chương trình chưa được cấu hình tiêu chí; trường `required` trả `null`.

Danh sách chuẩn gồm Ngoại ngữ, Tin học, Tiếng Anh tăng cường, Kỹ năng mềm, Nghiên cứu khoa học, Giáo dục thể chất, Giáo dục quốc phòng và Sinh hoạt đầu khóa.

API hợp nhất dữ liệu theo `StudentID` từ bảng chứng chỉ, kết quả xét chứng chỉ và kết quả xét tốt nghiệp. `evidenceSources` cho biết nguồn nào đã xác nhận trạng thái đạt.

## Điều kiện kết nối dữ liệu tài chính

Các API tài chính dùng connection `DefaultConnection` hiện có và truy vấn chéo sang database `[AccountsFee]` trên cùng SQL Server. Không cần thêm hoặc đổi connection string production, nhưng tài khoản SQL của API phải có quyền `SELECT` trên cả `CoreUis` và `AccountsFee`.