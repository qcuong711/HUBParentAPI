using System.ComponentModel.DataAnnotations;

namespace Api.Application.Dtos;

/// <summary>Thông tin dùng để xác minh số điện thoại phụ huynh trong UIS.</summary>
public sealed record VerifyParentPhoneRequest
{
    [Required, StringLength(20, MinimumLength = 1)]
    public required string StudentCode { get; init; }

    [Required, StringLength(40, MinimumLength = 1)]
    public required string Phone { get; init; }
}
