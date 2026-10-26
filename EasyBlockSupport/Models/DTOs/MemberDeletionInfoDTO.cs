// Models/DTOs/MemberDeletionDTOs.cs
namespace EasyBlockSupport.Models.DTOs
{
    public class MemberDeletionInfoDTO
    {
        public int Id { get; set; }
        public string MemberNo { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string? Idno { get; set; }
        public string? Email { get; set; }
        public string? MobileNo { get; set; }
        public string? Employer { get; set; }
        public string? Station { get; set; }
        public string? CompanyCode { get; set; }
        public decimal? RegFee { get; set; }
        public decimal? InitShares { get; set; }
        public decimal? ShareCap { get; set; }
        public double? MonthlyContr { get; set; }
        public string? MembershipType { get; set; }
        public short? Status { get; set; }
        public bool? Withdrawn { get; set; }
        public bool? Archived { get; set; }
        public DateTime? ApplicDate { get; set; }
        public DateTime? EffectDate { get; set; }

        // Wallet summary
        public bool HasWallet { get; set; }
        public string? WalletAddress { get; set; }
        public decimal WalletBalance { get; set; }
        public decimal WalletCapitalBalance { get; set; }
        public decimal WalletDepositBalance { get; set; }

        // Dependency counts (so the support user sees the blast radius)
        public int ContributionCount { get; set; }
        public int ShareRowCount { get; set; }
        public int LoanCount { get; set; }
        public int NextOfKeenCount { get; set; }
    }

    public class MemberDeleteResultDTO
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public int MemberId { get; set; }
        public string MemberNo { get; set; } = string.Empty;
        public string? WalletAddressDeleted { get; set; }
        public string? BlockchainTxId { get; set; }
        public DateTime DeletedAt { get; set; }
        public string DeletedBy { get; set; } = string.Empty;
    }
}