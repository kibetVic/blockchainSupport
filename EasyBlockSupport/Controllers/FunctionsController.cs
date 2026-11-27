using EasyBlockSupport.Data;
using EasyBlockSupport.Models;
using EasyBlockSupport.Models.DTOs;
using EasyBlockSupport.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EasyBlockSupport.Controllers
{
    public class FunctionsController : Controller
    {
        private readonly ILogger<FunctionsController> _logger;
        private readonly IFunctionService _functionService;              // ← interface
        private readonly IBlockchainService _blockchainService;          // ← interface
        private readonly ICompanyContextService _companyContextService;  // ← interface
        private readonly ApplicationDbContext _context;

        public FunctionsController(
            ILogger<FunctionsController> logger,
            IFunctionService functionService,
            IBlockchainService blockchainService,
            ICompanyContextService companyContextService,
            ApplicationDbContext context)
        {
            _logger = logger;
            _functionService = functionService;
            _blockchainService = blockchainService;
            _companyContextService = companyContextService;
            _context = context;
        }

        public IActionResult Index()
        {
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> Reverse(string searchTerm)
        {
            try
            {
                ViewBag.SearchTerm = searchTerm;

                // No search yet → render Reverse.cshtml with an empty DTO
                if (string.IsNullOrEmpty(searchTerm))
                {
                    return View("Reverse", new ContributionReverseDTO());
                }

                var contributions = await _functionService.SearchContributionsAsync(null, null, null, null);

                // ============================================================
                // STEP 1: find the ORIGINAL row (ignore reversal rows here)
                // ============================================================
                var contribution = contributions.FirstOrDefault(c =>
                    !string.IsNullOrEmpty(c.ReceiptNo) &&
                    !c.ReceiptNo.Contains("-REVERSAL") &&
                    !c.ReceiptNo.Contains("-REV") &&
                    ((c.ReceiptNo != null && c.ReceiptNo.Equals(searchTerm, StringComparison.OrdinalIgnoreCase)) ||
                     (c.TransactionNo != null && c.TransactionNo.Equals(searchTerm, StringComparison.OrdinalIgnoreCase))));

                // ============================================================
                // STEP 2: find any REVERSAL row that references the search term
                //         (either the original receipt or a transaction no)
                // ============================================================
                var existingReversal = contributions.FirstOrDefault(c =>
                    (c.ReceiptNo != null && c.ReceiptNo.Contains("-REVERSAL")
                        && c.ReceiptNo.Contains(searchTerm, StringComparison.OrdinalIgnoreCase))
                    ||
                    (c.TransactionNo != null && c.TransactionNo.Contains("-REV")
                        && c.TransactionNo.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)));

                // ============================================================
                // STEP 3: if a reversal already exists, show the error FIRST
                // ============================================================
                if (existingReversal != null)
                {
                    ViewBag.ErrorMessage =
                        $"Transaction '{searchTerm}' has already been reversed. " +
                        $"Reversal Receipt: {existingReversal.ReceiptNo}";
                    return View("Reverse", new ContributionReverseDTO());
                }

                // ============================================================
                // STEP 4: original not found at all → generic not-found error
                // ============================================================
                if (contribution == null)
                {
                    ViewBag.ErrorMessage =
                        $"No transaction found with Receipt/Transaction Number: '{searchTerm}'";
                    return View("Reverse", new ContributionReverseDTO());
                }

                // ============================================================
                // STEP 5: the original itself is marked REVERSED → show error
                // ============================================================
                if (!string.IsNullOrEmpty(contribution.Status) &&
                    contribution.Status.Equals("REVERSED", StringComparison.OrdinalIgnoreCase))
                {
                    ViewBag.ErrorMessage = $"Transaction '{searchTerm}' has already been reversed.";
                    return View("Reverse", new ContributionReverseDTO());
                }

                // ============================================================
                // STEP 6: everything clean → show confirmation panel
                // ============================================================
                var reverseDto = new ContributionReverseDTO
                {
                    ContributionId = contribution.Id,
                    ReceiptNo = contribution.ReceiptNo,
                    MemberNo = contribution.MemberNo,
                    MemberName = contribution.MemberName,
                    Amount = contribution.Amount,
                    ShareTypeName = contribution.ShareTypeName,
                    TransactionDate = contribution.TransactionDate,
                    CreatedBy = contribution.CreatedBy,
                    BlockchainTxId = contribution.BlockchainTxId,
                    ReverseReason = string.Empty
                };

                return View("Reverse", reverseDto);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error searching contribution for reversal");
                ViewBag.ErrorMessage = $"Error: {ex.Message}";
                return View("Reverse", new ContributionReverseDTO());
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reverse(ContributionReverseDTO reverseDto)
        {
            try
            {
                _logger.LogInformation("Reverse contribution POST for ID: {Id}", reverseDto.ContributionId);

                if (!ModelState.IsValid)
                {
                    // Re-render the SAME combined view; the search box is still there,
                    // and the confirmation panel re-displays with validation errors.
                    ViewBag.SearchTerm = reverseDto.ReceiptNo;
                    return View("Reverse", reverseDto);
                }

                var reversedBy = User.Identity?.Name ?? "SYSTEM";

                var result = await _functionService.ReverseContributionAsync(
                    reverseDto.ContributionId,
                    reverseDto.ReverseReason,
                    reversedBy);

                if (result.Success)
                {
                    TempData["SuccessMessage"] = result.Message;
                    // Go back to a clean search page (empty DTO)
                    return RedirectToAction("Reverse");
                }

                TempData["ErrorMessage"] = result.Message;
                ViewBag.SearchTerm = reverseDto.ReceiptNo;
                return View("Reverse", reverseDto);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reversing contribution {Id}", reverseDto.ContributionId);
                TempData["ErrorMessage"] = $"Error reversing contribution: {ex.Message}";
                ViewBag.SearchTerm = reverseDto.ReceiptNo;
                return View("Reverse", reverseDto);
            }
        }

        [HttpGet]
        public IActionResult DeleteContributionIndex()
        {
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> GetContributionDetailsForDeletion(string searchTerm)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(searchTerm))
                    return Json(new { success = false, message = "Please provide a receipt or transaction number." });

                var contribution = await _functionService
                    .GetContributionByReceiptOrTransactionAsync(searchTerm, GetUserCompanyCode());

                if (contribution == null)
                {
                    return Json(new
                    {
                        success = false,
                        message = $"No contribution found with receipt/transaction number '{searchTerm}'."
                    });
                }

                // If the ROW ITSELF is a reversal, refuse — deleting a reversal
                // directly would leave the original out of sync.
                bool isReversalRow =
                    (contribution.ReceiptNo != null
                        && (contribution.ReceiptNo.Contains("-REVERSAL") || contribution.ReceiptNo.Contains("-REV")))
                    || (contribution.TransactionNo != null && contribution.TransactionNo.Contains("-REV"))
                    || string.Equals(contribution.Status, "REVERSED", StringComparison.OrdinalIgnoreCase);

                if (isReversalRow)
                {
                    return Json(new
                    {
                        success = false,
                        message = $"'{searchTerm}' is a reversal row. Search for the original receipt instead — " +
                                  $"deleting the original will also remove its reversal."
                    });
                }

                return Json(new
                {
                    success = true,
                    contribution = new
                    {
                        id = contribution.Id,
                        receiptNo = contribution.ReceiptNo,
                        transactionNo = contribution.TransactionNo,
                        memberNo = contribution.MemberNo,
                        memberName = contribution.MemberName,
                        shareTypeName = contribution.ShareTypeName,
                        amount = contribution.Amount,
                        transactionDate = contribution.TransactionDate.ToString("yyyy-MM-dd HH:mm"),
                        createdBy = contribution.CreatedBy,
                        blockchainTxId = contribution.BlockchainTxId
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error looking up contribution {SearchTerm}", searchTerm);
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmDeleteContribution(int contributionId, string reason)
        {
            try
            {
                if (contributionId <= 0)
                {
                    TempData["ErrorMessage"] = "A valid contribution must be selected.";
                    return RedirectToAction("DeleteContributionIndex");
                }

                if (string.IsNullOrWhiteSpace(reason))
                {
                    TempData["ErrorMessage"] = "Please provide a reason for deleting the contribution.";
                    return RedirectToAction("DeleteContributionIndex");
                }

                var companyCode = GetUserCompanyCode();
                var userId = User.Identity?.Name ?? "SYSTEM";

                await _functionService.DeleteContributionAsync(contributionId, companyCode, userId, reason);

                TempData["SuccessMessage"] = $"Contribution has been permanently deleted.";
                return RedirectToAction("DeleteContributionIndex");
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Unauthorized delete attempt for contribution {Id}", contributionId);
                TempData["ErrorMessage"] = "You are not authorized to delete that contribution.";
                return RedirectToAction("DeleteContributionIndex");
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "Delete refused for contribution {Id}: {Message}", contributionId, ex.Message);
                TempData["ErrorMessage"] = ex.Message;
                return RedirectToAction("DeleteContributionIndex");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error deleting contribution {Id}", contributionId);
                TempData["ErrorMessage"] = "An unexpected error occurred while deleting the contribution.";
                return RedirectToAction("DeleteContributionIndex");
            }
        }

        [HttpGet]
        public IActionResult DeleteLoanIndex()
        {
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> GetLoanDetailsForDeletion(string searchTerm)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(searchTerm))
                    return Json(new { success = false, message = "Please enter a loan number or member number." });

                var companyCode = GetUserCompanyCode();

                var loan = await _functionService.GetLoanForDeletionAsync(searchTerm, companyCode);

                if (loan == null)
                {
                    return Json(new
                    {
                        success = false,
                        message = $"No loan found for loan number or member number '{searchTerm}'."
                    });
                }

                // Shape the response exactly as your view's render() expects
                return Json(new
                {
                    success = true,
                    loan = new
                    {
                        loanNo = loan.LoanNo,
                        memberNo = loan.MemberNo,
                        memberName = loan.MemberName,
                        loanType = loan.LoanType,
                        principalAmount = loan.PrincipalAmount,
                        status = loan.Status,
                        applicationDate = loan.ApplicationDate,
                        interestRate = loan.InterestRate,
                        repayPeriod = loan.RepayPeriod,
                        repayMethod = loan.RepayMethod,
                        hasEndorsement = loan.HasEndorsement,
                        otherLoansForMember = loan.OtherLoansForMember,
                        guarantors = loan.Guarantors.Select(g => new
                        {
                            memberNo = g.MemberNo,
                            name = g.Name,
                            amount = g.Amount
                        }),
                        collateralGuarantees = loan.CollateralGuarantees.Select(c => new
                        {
                            colCode = c.ColCode,
                            docNo = c.DocNo,
                            marketValue = c.MarketValue,
                            guaranteeAmount = c.GuaranteeAmount
                        })
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error looking up loan for deletion {SearchTerm}", searchTerm);
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmDeleteLoan(string loanNo, string reason)
        {
            try
            {
                _logger.LogInformation("ConfirmDeleteLoan POST called for loan {LoanNo}", loanNo);

                // -------- Input validation --------
                if (string.IsNullOrWhiteSpace(loanNo))
                {
                    TempData["ErrorMessage"] = "Loan number is required.";
                    return RedirectToAction("DeleteLoanIndex");
                }

                if (string.IsNullOrWhiteSpace(reason))
                {
                    TempData["ErrorMessage"] = "Please provide a reason for deleting the loan.";
                    return RedirectToAction("DeleteLoanIndex");
                }

                // -------- Company code is resolved SERVER-SIDE --------
                // Never accept companyCode from the form. This is what
                // prevents one SACCO from deleting another SACCO's loans.
                var companyCode = GetUserCompanyCode();
                var userId = User.Identity?.Name ?? "SYSTEM";

                // -------- Call the hardened service --------
                await _functionService.DeleteLoanAsync(loanNo, companyCode, userId, reason);

                TempData["SuccessMessage"] = $"Loan {loanNo} has been successfully deleted.";
                return RedirectToAction("DeleteLoanIndex");
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Unauthorized delete attempt for loan {LoanNo}", loanNo);
                TempData["ErrorMessage"] = "You are not authorized to delete that loan.";
                return RedirectToAction("DeleteLoanIndex");
            }
            catch (InvalidOperationException ex)
            {
                // These are our business-rule refusals (already disbursed, has payments, cross-company, etc.)
                _logger.LogWarning(ex, "Delete refused for loan {LoanNo}: {Message}", loanNo, ex.Message);
                TempData["ErrorMessage"] = ex.Message;
                return RedirectToAction("DeleteLoanIndex");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error deleting loan {LoanNo}", loanNo);
                TempData["ErrorMessage"] = "An unexpected error occurred while deleting the loan.";
                return RedirectToAction("DeleteLoanIndex");
            }
        }
        private string GetUserCompanyCode()
        {
            // 1. Try claim (recommended)
            var code = User?.FindFirst("CompanyCode")?.Value;

            // 2. Fall back to session if your app stores it there
            if (string.IsNullOrEmpty(code))
                code = HttpContext?.Session?.GetString("CompanyCode");

            // 3. If your app has a company context service, use it
            // if (string.IsNullOrEmpty(code))
            //     code = _companyContextService.GetCurrentCompanyCode();

            if (string.IsNullOrEmpty(code))
                throw new InvalidOperationException(
                    "Company code could not be determined for the current user.");

            return code;
        }



        // ============================================================
        // JOURNAL ACTIONS
        // ============================================================

        [HttpGet]
        public IActionResult JournalActions()
        {
            return View();
        }

        /// <summary>
        /// Resolves a search term to a journal GROUP — (VNO, narration) — using this priority:
        ///   1. Journals.VNO                     (exact, case-insensitive) → capture NARATION
        ///   2. Gltransactions.TransactionNo     (exact) → capture DocumentNo + TransDescript
        ///   3. Journals.Transactionno           (exact) → capture VNO + NARATION
        ///
        /// The unit of work is (VNO, narration). Sibling journals under the same VNO are
        /// NEVER loaded into the working set, so a search for one journal's transaction
        /// number can never accidentally include another journal's rows.
        ///
        /// Then loads all Journals + JournalsListing + Gltransactions rows for that
        /// (VNO, narration) group and validates that all three tables agree on the
        /// narration. Mismatches are returned as narrationIssues and block reverse/delete.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetJournalDetails(string searchTerm)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(searchTerm))
                    return Json(new { success = false, message = "Voucher / Transaction number is required." });

                var term = searchTerm.Trim();
                var termLower = term.ToLowerInvariant();

                // ------------------------------------------------------------
                // STEP 1 — resolve VNO + narration (the GROUP key)
                // ------------------------------------------------------------
                string? resolvedVno = null;
                string? resolvedNarration = null;
                string matchedBy = string.Empty;

                // 1a. exact VNO in Journals — capture its narration
                var vnoHit = await _context.Journals
                    .Where(j => j.VNO != null && j.VNO.ToLower() == termLower)
                    .OrderBy(j => j.JVID)
                    .Select(j => new { j.VNO, j.NARATION })
                    .FirstOrDefaultAsync();

                if (vnoHit != null)
                {
                    resolvedVno = vnoHit.VNO;
                    resolvedNarration = (vnoHit.NARATION ?? string.Empty).Trim();
                    matchedBy = "VNO";
                }

                // 1b. exact TransactionNo in Gltransactions → DocumentNo + TransDescript
                if (string.IsNullOrEmpty(resolvedVno))
                {
                    var glHit = await _context.Gltransactions
                        .Where(g => g.TransactionNo != null && g.TransactionNo.ToLower() == termLower)
                        .OrderByDescending(g => g.TransDate)
                        .Select(g => new { g.DocumentNo, g.TransDescript })
                        .FirstOrDefaultAsync();

                    if (glHit != null && !string.IsNullOrEmpty(glHit.DocumentNo))
                    {
                        resolvedVno = glHit.DocumentNo;
                        resolvedNarration = (glHit.TransDescript ?? string.Empty).Trim();
                        matchedBy = "GlTransactionNo";
                    }
                }

                // 1c. fallback: exact Transactionno in Journals → VNO + narration
                if (string.IsNullOrEmpty(resolvedVno))
                {
                    var jTxHit = await _context.Journals
                        .Where(j => j.Transactionno != null && j.Transactionno.ToLower() == termLower)
                        .OrderBy(j => j.JVID)
                        .Select(j => new { j.VNO, j.NARATION })
                        .FirstOrDefaultAsync();

                    if (jTxHit != null)
                    {
                        resolvedVno = jTxHit.VNO;
                        resolvedNarration = (jTxHit.NARATION ?? string.Empty).Trim();
                        matchedBy = "JournalTransactionNo";
                    }
                }

                if (string.IsNullOrEmpty(resolvedVno))
                {
                    return Json(new
                    {
                        success = false,
                        message = $"Journal '{searchTerm}' was not found in Journals, JournalsListing or Gltransactions."
                    });
                }

                if (string.IsNullOrEmpty(resolvedNarration))
                {
                    // We found a VNO but couldn't derive a narration — treat as not found,
                    // because the group key is incomplete.
                    return Json(new
                    {
                        success = false,
                        message = $"Voucher '{resolvedVno}' was found but its narration is empty; cannot determine which journal group to load."
                    });
                }

                var narrationLower = resolvedNarration.ToLowerInvariant();

                // ------------------------------------------------------------
                // STEP 2 — load ALL rows for (VNO, narration) only
                // ------------------------------------------------------------
                var journals = await _context.Journals
                    .Where(j => j.VNO == resolvedVno
                             && j.NARATION != null
                             && j.NARATION.Trim().ToLower() == narrationLower)
                    .OrderBy(j => j.JVID)
                    .ToListAsync();

                if (!journals.Any())
                {
                    return Json(new
                    {
                        success = false,
                        message = $"Voucher '{resolvedVno}' has no Journals rows with narration '{resolvedNarration}'."
                    });
                }

                var listings = await _context.JournalsListings
                    .Where(l => l.VoucherNo == resolvedVno
                             && l.Narration != null
                             && l.Narration.Trim().ToLower() == narrationLower)
                    .ToListAsync();

                var glRows = await _context.Gltransactions
                    .Where(g => g.DocumentNo == resolvedVno
                             && g.TransDescript != null
                             && g.TransDescript.Trim().ToLower() == narrationLower)
                    .OrderBy(g => g.TransDate)
                    .ToListAsync();

                // ------------------------------------------------------------
                // STEP 3 — narration consistency validation
                // ------------------------------------------------------------
                var narrationIssues = new List<object>();

                bool Matches(string? candidate) =>
                    string.Equals(
                        (candidate ?? string.Empty).Trim(),
                        resolvedNarration.Trim(),
                        StringComparison.OrdinalIgnoreCase);

                foreach (var j in journals)
                {
                    if (!Matches(j.NARATION))
                        narrationIssues.Add(new
                        {
                            source = "Journals",
                            jvid = j.JVID,
                            accountNo = j.ACCNO,
                            actual = j.NARATION,
                            expected = resolvedNarration
                        });
                }

                foreach (var l in listings)
                {
                    if (!Matches(l.Narration))
                        narrationIssues.Add(new
                        {
                            source = "JournalsListing",
                            jvid = (long?)null,
                            accountNo = l.AccountNo,
                            actual = l.Narration,
                            expected = resolvedNarration
                        });
                }

                foreach (var g in glRows)
                {
                    if (!Matches(g.TransDescript))
                        narrationIssues.Add(new
                        {
                            source = "Gltransactions",
                            jvid = (long?)null,
                            accountNo = g.DrAccNo ?? g.CrAccNo,
                            actual = g.TransDescript,
                            expected = resolvedNarration
                        });
                }

                // If GL rows exist for this VNO but none matched the narration,
                // the journal group is missing its GL posting → that's a validation failure.
                var glRowsForVno = await _context.Gltransactions
                    .Where(g => g.DocumentNo == resolvedVno)
                    .CountAsync();

                if (glRowsForVno > 0 && glRows.Count == 0)
                {
                    narrationIssues.Add(new
                    {
                        source = "Gltransactions",
                        jvid = (long?)null,
                        accountNo = (string?)null,
                        actual = (string?)null,
                        expected = resolvedNarration,
                        note = $"Voucher '{resolvedVno}' has {glRowsForVno} GL row(s) but none with TransDescript = '{resolvedNarration}'."
                    });
                }

                bool narrationValid = narrationIssues.Count == 0;

                // ------------------------------------------------------------
                // STEP 4 — sibling journals under the same VNO (informational)
                // ------------------------------------------------------------
                var siblingJournals = await _context.Journals
                    .Where(j => j.VNO == resolvedVno
                             && (j.NARATION == null || j.NARATION.Trim().ToLower() != narrationLower))
                    .GroupBy(j => (j.NARATION ?? string.Empty).Trim())
                    .Select(grp => new
                    {
                        narration = grp.Key,
                        count = grp.Count(),
                        debit = grp.Where(x => x.TRANSTYPE == "DR").Sum(x => x.AMOUNT ?? 0),
                        credit = grp.Where(x => x.TRANSTYPE == "CR").Sum(x => x.AMOUNT ?? 0)
                    })
                    .ToListAsync();

                // ------------------------------------------------------------
                // STEP 5 — totals + response
                // ------------------------------------------------------------
                var dr = journals.Where(j => j.TRANSTYPE == "DR").Sum(j => j.AMOUNT ?? 0);
                var cr = journals.Where(j => j.TRANSTYPE == "CR").Sum(j => j.AMOUNT ?? 0);

                bool balanced = Math.Abs(dr - cr) <= 0.01m;

                string? blockingMessage = null;
                if (!narrationValid)
                    blockingMessage = $"Narration mismatch across Journals / JournalsListing / Gltransactions " +
                                      $"for voucher '{resolvedVno}' and narration '{resolvedNarration}'. " +
                                      $"Reverse and delete are blocked until the data is corrected.";
                else if (!balanced)
                    blockingMessage = $"Journal group is not balanced. DR={dr:N2}, CR={cr:N2}.";

                var first = journals.First();

                return Json(new
                {
                    success = true,
                    narrationValid,
                    balanced,
                    blockingMessage,
                    matchedBy,
                    resolvedVoucherNo = resolvedVno,
                    resolvedNarration,
                    searchedTransactionNo = term,
                    journal = new
                    {
                        voucherNo = resolvedVno,
                        narration = resolvedNarration,
                        voucherDate = first.TRANSDATE?.ToString("yyyy-MM-dd HH:mm"),
                        memberNo = first.MEMBERNO,
                        loanNo = first.Loanno,
                        companyCode = first.CompanyCode,
                        posted = first.POSTED,
                        postedDate = first.POSTEDDATE?.ToString("yyyy-MM-dd HH:mm"),
                        createdBy = first.AUDITID,
                        totalDebit = dr,
                        totalCredit = cr,
                        balanced,
                        entryCount = journals.Count,
                        listingCount = listings.Count,
                        glRowCount = glRows.Count,

                        lines = journals.Select(j => new
                        {
                            jvid = j.JVID,
                            transactionNo = j.Transactionno,
                            accountNo = j.ACCNO,
                            accountName = j.NAME,
                            narration = j.NARATION,
                            debit = j.TRANSTYPE == "DR" ? (j.AMOUNT ?? 0) : 0,
                            credit = j.TRANSTYPE == "CR" ? (j.AMOUNT ?? 0) : 0
                        }),

                        listingLines = listings.Select(l => new
                        {
                            voucherNo = l.VoucherNo,
                            accountNo = l.AccountNo,
                            accountName = l.AccountName,
                            narration = l.Narration,
                            memberNo = l.MemberNo,
                            shareType = l.ShareType,
                            loanNo = l.LoanNo,
                            amountDr = l.AmountDr,
                            amountCr = l.AmountCr,
                            amount = l.Amount,
                            transType = l.TransType,
                            transactionNo = l.TransactionNo,
                            transDate = l.TransDate?.ToString("yyyy-MM-dd HH:mm")
                        }),

                        glLines = glRows.Select(g => new
                        {
                            transDate = g.TransDate.ToString("yyyy-MM-dd HH:mm"),
                            drAccNo = g.DrAccNo,
                            crAccNo = g.CrAccNo,
                            amount = g.Amount,
                            documentNo = g.DocumentNo,
                            transactionNo = g.TransactionNo,
                            source = g.Source,
                            description = g.TransDescript,
                            narrationMatches = Matches(g.TransDescript)
                        }),

                        narrationIssues,

                        siblingJournals = siblingJournals.Select(s => new
                        {
                            narration = s.narration,
                            count = s.count,
                            debit = s.debit,
                            credit = s.credit
                        })
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error looking up journal {SearchTerm}", searchTerm);
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmReverseJournal(string voucherNo, string narration, string reason)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(voucherNo))
                {
                    TempData["ErrorMessage"] = "Voucher number is required.";
                    return RedirectToAction("JournalActions");
                }
                if (string.IsNullOrWhiteSpace(narration))
                {
                    TempData["ErrorMessage"] = "Narration is required to identify the exact journal group.";
                    return RedirectToAction("JournalActions");
                }
                if (string.IsNullOrWhiteSpace(reason))
                {
                    TempData["ErrorMessage"] = "Please provide a reason for reversing the journal.";
                    return RedirectToAction("JournalActions");
                }

                var companyCode = GetUserCompanyCode();
                var userId = User.Identity?.Name ?? "SYSTEM";

                var result = await _functionService.ReverseJournalAsync(
                    voucherNo, narration, companyCode, userId, reason);

                TempData["SuccessMessage"] = result.Message;
                return RedirectToAction("JournalActions");
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "Reverse refused for journal {Voucher} / {Narration}: {Message}",
                    voucherNo, narration, ex.Message);
                TempData["ErrorMessage"] = ex.Message;
                return RedirectToAction("JournalActions");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error reversing journal {Voucher}", voucherNo);
                TempData["ErrorMessage"] = "An unexpected error occurred while reversing the journal.";
                return RedirectToAction("JournalActions");
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmDeleteJournal(string voucherNo, string narration, string reason)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(voucherNo))
                {
                    TempData["ErrorMessage"] = "Voucher number is required.";
                    return RedirectToAction("JournalActions");
                }
                if (string.IsNullOrWhiteSpace(narration))
                {
                    TempData["ErrorMessage"] = "Narration is required to identify the exact journal group.";
                    return RedirectToAction("JournalActions");
                }
                if (string.IsNullOrWhiteSpace(reason))
                {
                    TempData["ErrorMessage"] = "Please provide a reason for deleting the journal.";
                    return RedirectToAction("JournalActions");
                }

                var companyCode = GetUserCompanyCode();
                var userId = User.Identity?.Name ?? "SYSTEM";

                var result = await _functionService.DeleteJournalAsync(
                    voucherNo, narration, companyCode, userId, reason);

                TempData["SuccessMessage"] = result.Message;
                return RedirectToAction("JournalActions");
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "Delete refused for journal {Voucher} / {Narration}: {Message}",
                    voucherNo, narration, ex.Message);
                TempData["ErrorMessage"] = ex.Message;
                return RedirectToAction("JournalActions");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error deleting journal {Voucher}", voucherNo);
                TempData["ErrorMessage"] = "An unexpected error occurred while deleting the journal.";
                return RedirectToAction("JournalActions");
            }
        }



        // ============================================================
        // MEMBER DELETION
        // ============================================================

        [HttpGet]
        public IActionResult DeleteMemberIndex()
        {
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> GetMemberDetailsForDeletion(string searchTerm)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(searchTerm))
                    return Json(new { success = false, message = "Please enter a member number." });

                var companyCode = GetUserCompanyCode();
                var member = await _functionService.GetMemberForDeletionAsync(searchTerm, companyCode);

                if (member == null)
                {
                    return Json(new
                    {
                        success = false,
                        message = $"No member found with member number '{searchTerm}'."
                    });
                }

                return Json(new
                {
                    success = true,
                    member = new
                    {
                        id = member.Id,
                        memberNo = member.MemberNo,
                        fullName = member.FullName,
                        idno = member.Idno,
                        email = member.Email,
                        mobileNo = member.MobileNo,
                        employer = member.Employer,
                        station = member.Station,
                        membershipType = member.MembershipType,
                        status = member.Status,
                        withdrawn = member.Withdrawn,
                        archived = member.Archived,
                        applicDate = member.ApplicDate?.ToString("yyyy-MM-dd"),
                        effectDate = member.EffectDate?.ToString("yyyy-MM-dd"),
                        hasWallet = member.HasWallet,
                        walletAddress = member.WalletAddress,
                        walletBalance = member.WalletBalance,
                        walletCapitalBalance = member.WalletCapitalBalance,
                        walletDepositBalance = member.WalletDepositBalance,
                        contributionCount = member.ContributionCount,
                        shareRowCount = member.ShareRowCount,
                        loanCount = member.LoanCount,
                        nextOfKeenCount = member.NextOfKeenCount
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error looking up member for deletion {SearchTerm}", searchTerm);
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmDeleteMember(int memberId, string reason)
        {
            try
            {
                if (memberId <= 0)
                {
                    TempData["ErrorMessage"] = "A valid member must be selected.";
                    return RedirectToAction("DeleteMemberIndex");
                }

                if (string.IsNullOrWhiteSpace(reason))
                {
                    TempData["ErrorMessage"] = "Please provide a reason for deleting the member.";
                    return RedirectToAction("DeleteMemberIndex");
                }

                var companyCode = GetUserCompanyCode();
                var userId = User.Identity?.Name ?? "SYSTEM";

                var result = await _functionService.DeleteMemberAsync(
                    memberId, companyCode, userId, reason);

                TempData["SuccessMessage"] = result.Message;
                return RedirectToAction("DeleteMemberIndex");
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Unauthorized delete attempt for member {Id}", memberId);
                TempData["ErrorMessage"] = "You are not authorized to delete that member.";
                return RedirectToAction("DeleteMemberIndex");
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "Delete refused for member {Id}: {Message}", memberId, ex.Message);
                TempData["ErrorMessage"] = ex.Message;
                return RedirectToAction("DeleteMemberIndex");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error deleting member {Id}", memberId);
                TempData["ErrorMessage"] = "An unexpected error occurred while deleting the member.";
                return RedirectToAction("DeleteMemberIndex");
            }
        }

        // ============================================================
        // MEMBER NUMBER UPDATE
        // ============================================================

        [HttpGet]
        public IActionResult UpdateMemberNoIndex()
        {
            // Render the search page. The company code is taken from the
            // logged-in user, NOT from the query string.
            return View();
        }

        /// <summary>
        /// AJAX: list members in the logged-in SACCO that match the search term.
        /// Used by the search box on the Update Member No page.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> SearchMembersForNumberUpdate(string? searchTerm)
        {
            try
            {
                var companyCode = GetUserCompanyCode();
                var results = await _functionService
                    .SearchMembersForNumberUpdateAsync(companyCode, searchTerm);

                return Json(new
                {
                    success = true,
                    companyCode,
                    members = results.Select(m => new
                    {
                        id = m.Id,
                        memberNo = m.MemberNo,
                        fullName = m.FullName,
                        idno = m.Idno,
                        mobileNo = m.MobileNo,
                        email = m.Email,
                        employer = m.Employer,
                        membershipType = m.MembershipType,
                        status = m.Status,
                        applicDate = m.ApplicDate?.ToString("yyyy-MM-dd"),
                        effectDate = m.EffectDate?.ToString("yyyy-MM-dd")
                    })
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error searching members for number update");
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        /// <summary>
        /// AJAX: load a single member by exact member number, with dependency
        /// counts so the UI can warn about the blast radius before editing.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetMemberForNumberUpdate(string memberNo)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(memberNo))
                    return Json(new { success = false, message = "Member number is required." });

                var companyCode = GetUserCompanyCode();
                var member = await _functionService
                    .GetMemberByNoForUpdateAsync(memberNo, companyCode);

                if (member == null)
                    return Json(new { success = false, message = $"No member found with member number '{memberNo}' in your SACCO." });

                return Json(new
                {
                    success = true,
                    member = new
                    {
                        id = member.Id,
                        memberNo = member.MemberNo,
                        fullName = member.FullName,
                        idno = member.Idno,
                        email = member.Email,
                        mobileNo = member.MobileNo,
                        employer = member.Employer,
                        station = member.Station,
                        companyCode = member.CompanyCode,
                        membershipType = member.MembershipType,
                        status = member.Status,
                        applicDate = member.ApplicDate?.ToString("yyyy-MM-dd"),
                        effectDate = member.EffectDate?.ToString("yyyy-MM-dd"),
                        contributionCount = member.ContributionCount,
                        shareRowCount = member.ShareRowCount,
                        loanCount = member.LoanCount,
                        nextOfKeenCount = member.NextOfKeenCount,
                        hasWallet = member.HasWallet,
                        walletAddress = member.WalletAddress,
                        walletBalance = member.WalletBalance,
                        references = member.References.Select(r => new
                        {
                            table = r.Table,
                            count = r.Count
                        })
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading member for number update");
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        /// <summary>
        /// POST: change the member number and cascade to every child table.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmUpdateMemberNo(UpdateMemberNoRequestDTO request)
        {
            try
            {
                if (!ModelState.IsValid)
                {
                    TempData["ErrorMessage"] = "Please correct the highlighted fields.";
                    return RedirectToAction("UpdateMemberNoIndex");
                }

                var companyCode = GetUserCompanyCode();
                var userId = User.Identity?.Name ?? "SYSTEM";

                var result = await _functionService
                    .UpdateMemberNumberAsync(request, companyCode, userId);

                TempData["SuccessMessage"] = result.Message;
                TempData["MemberNoUpdateInfo"] = System.Text.Json.JsonSerializer.Serialize(new
                {
                    oldMemberNo = result.OldMemberNo,
                    newMemberNo = result.NewMemberNo,
                    blockchainTxId = result.BlockchainTxId,
                    rowsUpdated = result.RowsUpdated
                });

                return RedirectToAction("UpdateMemberNoIndex");
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Unauthorized member-number update attempt");
                TempData["ErrorMessage"] = "You are not authorized to change member numbers.";
                return RedirectToAction("UpdateMemberNoIndex");
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "Member-number update refused: {Message}", ex.Message);
                TempData["ErrorMessage"] = ex.Message;
                return RedirectToAction("UpdateMemberNoIndex");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error updating member number");
                TempData["ErrorMessage"] = "An unexpected error occurred while updating the member number.";
                return RedirectToAction("UpdateMemberNoIndex");
            }
        }
    }
}
