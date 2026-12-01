using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MosqueRegistrationApp.Data;
using MosqueRegistrationApp.Models;

namespace MosqueRegistrationApp.Pages.Admin
{
    [Authorize(Roles = Roles.Admin)]
    public class DashboardModel : PageModel
    {
        public const int PageSize = 20;

        private const string AllFilter = "All";
        private const string PendingStatus = "Pending";
        private const string ApprovedStatus = "Approved";
        private const string RejectedStatus = "Rejected";

        // A phone number such as +60 12-345 6789 is safe to export unchanged
        private static readonly Regex PlainPhoneNumber = new Regex(@"^\+[0-9][0-9 ()\-]*$");

        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly ILogger<DashboardModel> _logger;

        public DashboardModel(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            ILogger<DashboardModel> logger)
        {
            _context = context;
            _userManager = userManager;
            _logger = logger;
        }

        public IList<AdminUserRowViewModel> RegisteredUsers { get; set; } = new List<AdminUserRowViewModel>();

        [BindProperty(SupportsGet = true)]
        public string SearchTerm { get; set; }

        [BindProperty(SupportsGet = true)]
        public string StatusFilter { get; set; }

        // Not named "Page": Razor Pages reserves that route value
        [BindProperty(SupportsGet = true)]
        public int PageNumber { get; set; } = 1;

        // Resource key of the message to show after a redirect
        [TempData]
        public string MessageKey { get; set; }

        [TempData]
        public bool MessageIsError { get; set; }

        // Counts follow the search term, so each tab shows what it will list
        public int AllCount { get; private set; }
        public int PendingCount { get; private set; }
        public int ApprovedCount { get; private set; }
        public int RejectedCount { get; private set; }

        // Records matching both the search term and the status filter
        public int TotalCount { get; private set; }
        public int TotalPages { get; private set; }

        public class AdminUserRowViewModel
        {
            public ApplicationUser User { get; set; }
            public bool IsSuperUser { get; set; }
            public bool IsAdmin { get; set; }
            public bool IsCurrentAdmin { get; set; }

            // Dependents of this member who match the search term
            public IReadOnlyList<DependentMatch> MatchedDependents { get; set; } = Array.Empty<DependentMatch>();
        }

        // Only what the list needs. Full details stay on the Dependents page.
        public record DependentMatch(string FullName, string Relationship);

        public async Task OnGetAsync()
        {
            NormalizeFilters();
            await LoadCountsAsync();

            TotalPages = Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));
            PageNumber = Math.Clamp(PageNumber, 1, TotalPages);

            var users = await ApplyOrdering(GetFilteredUsersQuery())
                .Skip((PageNumber - 1) * PageSize)
                .Take(PageSize)
                .AsNoTracking()
                .ToListAsync();

            // Two role lookups in total, instead of two for every user
            var superUserIds = await GetUserIdsInRoleAsync(Roles.SuperUser);
            var adminIds = await GetUserIdsInRoleAsync(Roles.Admin);
            var currentUserId = _userManager.GetUserId(User);

            var matches = await FindMatchedDependentsAsync(users);

            RegisteredUsers = users
                .Select(user => new AdminUserRowViewModel
                {
                    User = user,
                    IsSuperUser = superUserIds.Contains(user.Id),
                    IsAdmin = adminIds.Contains(user.Id),
                    IsCurrentAdmin = user.Id == currentUserId,
                    MatchedDependents = matches[user.Id].ToList()
                })
                .ToList();
        }

        public async Task<IActionResult> OnPostUpdateStatusAsync(string userId, string status)
        {
            // Only the two decisions the page offers are accepted
            if (string.IsNullOrEmpty(userId) || (status != ApprovedStatus && status != RejectedStatus))
            {
                return BadRequest();
            }

            var user = await _context.Users.FindAsync(userId);
            if (user == null) return NotFound();

            if (await IsProtectedAsync(user))
            {
                return BackToList("MsgProtected", isError: true);
            }

            if (user.ApprovalStatus != status)
            {
                var previousStatus = user.ApprovalStatus;
                user.ApprovalStatus = status;
                await _context.SaveChangesAsync();

                _logger.LogInformation(
                    "Admin {AdminId} changed status of user {UserId} from {PreviousStatus} to {NewStatus}",
                    _userManager.GetUserId(User), user.Id, previousStatus, status);
            }

            return BackToList(status == ApprovedStatus ? "MsgApproved" : "MsgRejected");
        }

        // The form states the wanted result, so a stale page or double submit can't flip the role back
        public async Task<IActionResult> OnPostToggleSuperUserAsync(string userId, bool? makeSuperUser)
        {
            if (string.IsNullOrEmpty(userId) || makeSuperUser == null) return BadRequest();

            var user = await _userManager.FindByIdAsync(userId);
            if (user == null) return NotFound();

            // Admins can't change their own role or another admin's role here
            if (await IsProtectedAsync(user))
            {
                return BackToList("MsgProtected", isError: true);
            }

            var successKey = makeSuperUser.Value ? "MsgPromoted" : "MsgDemoted";

            if (await _userManager.IsInRoleAsync(user, Roles.SuperUser) == makeSuperUser.Value)
            {
                return BackToList(successKey);
            }

            var result = makeSuperUser.Value
                ? await _userManager.AddToRoleAsync(user, Roles.SuperUser)
                : await _userManager.RemoveFromRoleAsync(user, Roles.SuperUser);

            if (result.Succeeded)
            {
                // Expires the user's existing sign-in at the next security stamp check,
                // so the old role doesn't stay in their cookie
                result = await _userManager.UpdateSecurityStampAsync(user);
            }

            if (!result.Succeeded)
            {
                _logger.LogWarning(
                    "Role change for user {UserId} failed: {Errors}",
                    user.Id, string.Join(", ", result.Errors.Select(e => e.Code)));
                return BackToList("MsgFailed", isError: true);
            }

            _logger.LogInformation(
                "Admin {AdminId} set Super User = {IsSuperUser} for user {UserId}",
                _userManager.GetUserId(User), makeSuperUser.Value, user.Id);

            return BackToList(successKey);
        }

        public async Task<IActionResult> OnPostExportCsvAsync()
        {
            NormalizeFilters();

            // All matching records, not only the page on screen
            var users = await ApplyOrdering(GetFilteredUsersQuery()).AsNoTracking().ToListAsync();

            var builder = new StringBuilder();
            builder.AppendLine("Full Name,IC Number,Phone Number,Address,Marital Status,Residency Duration (Years),Status,Username");

            foreach (var user in users)
            {
                string fullName = EscapeCsvField(user.FullName);
                string icNumber = EscapeCsvField(user.IcNumber);
                string phoneNumber = EscapeCsvField(user.PhoneNumber);
                string address = EscapeCsvField(user.CurrentAddress);
                string maritalStatus = EscapeCsvField(user.MaritalStatus);
                string status = EscapeCsvField(user.ApprovalStatus);
                string username = EscapeCsvField(user.UserName);

                builder.AppendLine($"{fullName},{icNumber},{phoneNumber},{address},{maritalStatus},{user.ResidencyDurationYears},{status},{username}");
            }

            _logger.LogInformation(
                "Admin {AdminId} exported {RecordCount} member records",
                _userManager.GetUserId(User), users.Count);

            // The byte order mark lets Excel read the file as UTF-8
            byte[] buffer = Encoding.UTF8.GetPreamble()
                .Concat(Encoding.UTF8.GetBytes(builder.ToString()))
                .ToArray();

            return File(buffer, "text/csv", $"Mosque_Members_Export_{DateTime.Now:yyyyMMdd}.csv");
        }

        private void NormalizeFilters()
        {
            SearchTerm = string.IsNullOrWhiteSpace(SearchTerm) ? null : SearchTerm.Trim();

            if (StatusFilter != PendingStatus && StatusFilter != ApprovedStatus && StatusFilter != RejectedStatus)
            {
                StatusFilter = AllFilter;
            }
        }

        private async Task LoadCountsAsync()
        {
            var counts = await GetSearchQuery()
                .GroupBy(u => u.ApprovalStatus)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync();

            AllCount = counts.Sum(c => c.Count);
            ApprovedCount = counts.Where(c => c.Status == ApprovedStatus).Sum(c => c.Count);
            RejectedCount = counts.Where(c => c.Status == RejectedStatus).Sum(c => c.Count);

            // Anything not decided is shown as pending, so count it that way
            PendingCount = AllCount - ApprovedCount - RejectedCount;

            TotalCount = StatusFilter switch
            {
                PendingStatus => PendingCount,
                ApprovedStatus => ApprovedCount,
                RejectedStatus => RejectedCount,
                _ => AllCount
            };
        }

        // A member matches on their own name or IC number, or on a dependent's
        private IQueryable<ApplicationUser> GetSearchQuery()
        {
            IQueryable<ApplicationUser> query = _context.Users;

            if (string.IsNullOrWhiteSpace(SearchTerm)) return query;

            var dependents = GetMatchingDependentsQuery();

            if (TryGetIcDigits(out var digits))
            {
                return query.Where(u =>
                    (u.IcNumber != null && u.IcNumber.Replace("-", "").Replace(" ", "").Contains(digits)) ||
                    dependents.Any(d => d.HeadUserId == u.Id));
            }

            // Lower case on both sides, because PostgreSQL matching is case-sensitive
            var name = SearchTerm.ToLower();

            return query.Where(u =>
                (u.FullName != null && u.FullName.ToLower().Contains(name)) ||
                (u.IcNumber != null && u.IcNumber.ToLower().Contains(name)) ||
                dependents.Any(d => d.HeadUserId == u.Id));
        }

        // Call only when there is a search term
        private IQueryable<Dependent> GetMatchingDependentsQuery()
        {
            if (TryGetIcDigits(out var digits))
            {
                // Dependents' IC numbers are stored as digits only
                return _context.Dependents.Where(d => d.IcNumber.Contains(digits));
            }

            var name = SearchTerm.ToLower();
            return _context.Dependents.Where(d => d.FullName.ToLower().Contains(name));
        }

        // True when the term is an IC number or part of one, with or without dashes
        private bool TryGetIcDigits(out string digits)
        {
            digits = SearchTerm.Replace("-", "").Replace(" ", "");
            return digits.Length > 0 && digits.All(char.IsAsciiDigit);
        }

        // One query for all the members on this page
        private async Task<ILookup<string, DependentMatch>> FindMatchedDependentsAsync(IList<ApplicationUser> users)
        {
            if (SearchTerm == null || users.Count == 0)
            {
                return Enumerable.Empty<DependentMatch>().ToLookup(m => string.Empty);
            }

            var userIds = users.Select(u => u.Id).ToList();

            var found = await GetMatchingDependentsQuery()
                .Where(d => userIds.Contains(d.HeadUserId))
                .OrderBy(d => d.FullName)
                .ThenBy(d => d.Id)
                .Select(d => new { d.HeadUserId, d.FullName, d.Relationship })
                .ToListAsync();

            if (found.Count > 0)
            {
                // Records who saw family members' names, without logging the search term
                _logger.LogInformation(
                    "Admin {AdminId} saw matching dependents of users {UserIds} in search results",
                    _userManager.GetUserId(User),
                    string.Join(", ", found.Select(f => f.HeadUserId).Distinct()));
            }

            return found.ToLookup(f => f.HeadUserId, f => new DependentMatch(f.FullName, f.Relationship));
        }

        private IQueryable<ApplicationUser> GetFilteredUsersQuery()
        {
            var query = GetSearchQuery();

            return StatusFilter switch
            {
                PendingStatus => query.Where(u => u.ApprovalStatus != ApprovedStatus && u.ApprovalStatus != RejectedStatus),
                ApprovedStatus => query.Where(u => u.ApprovalStatus == ApprovedStatus),
                RejectedStatus => query.Where(u => u.ApprovalStatus == RejectedStatus),
                _ => query
            };
        }

        // Pending first, then by name. Id keeps the order stable between pages.
        private static IQueryable<ApplicationUser> ApplyOrdering(IQueryable<ApplicationUser> query)
        {
            return query
                .OrderBy(u => u.ApprovalStatus == ApprovedStatus || u.ApprovalStatus == RejectedStatus)
                .ThenBy(u => u.FullName)
                .ThenBy(u => u.Id);
        }

        private async Task<HashSet<string>> GetUserIdsInRoleAsync(string role)
        {
            var users = await _userManager.GetUsersInRoleAsync(role);
            return users.Select(u => u.Id).ToHashSet();
        }

        private async Task<bool> IsProtectedAsync(ApplicationUser user)
        {
            return user.Id == _userManager.GetUserId(User)
                || await _userManager.IsInRoleAsync(user, Roles.Admin);
        }

        private IActionResult BackToList(string messageKey, bool isError = false)
        {
            MessageKey = messageKey;
            MessageIsError = isError;
            return RedirectToPage(new { SearchTerm, StatusFilter, PageNumber });
        }

        private static string EscapeCsvField(string field)
        {
            if (string.IsNullOrEmpty(field)) return "\"\"";

            // Stops spreadsheet apps from running a member's input as a formula
            if ("=+-@\t\r".IndexOf(field[0]) >= 0 && !PlainPhoneNumber.IsMatch(field))
            {
                field = "'" + field;
            }

            if (field.Contains(",") || field.Contains("\"") || field.Contains("\n") || field.Contains("\r"))
            {
                return $"\"{field.Replace("\"", "\"\"")}\"";
            }
            return field;
        }
    }
}