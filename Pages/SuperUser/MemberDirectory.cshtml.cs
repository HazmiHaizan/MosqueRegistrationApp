#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MosqueRegistrationApp.Data;
using MosqueRegistrationApp.Models;

namespace MosqueRegistrationApp.Pages.SuperUser
{
    [Authorize(Roles = "Admin,SuperUser")]
    public class MemberDirectoryModel : PageModel
    {
        public const int PageSize = 20;

        // Shorter terms would list large numbers of family members at once
        public const int MinDependentNameLength = 3;

        private const string AllFilter = "All";
        private const string PendingStatus = "Pending";
        private const string ApprovedStatus = "Approved";
        private const string RejectedStatus = "Rejected";

        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;

        private readonly ILogger<MemberDirectoryModel> _logger;

        public MemberDirectoryModel(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            ILogger<MemberDirectoryModel> logger)
        {
            _context = context;
            _userManager = userManager;
            _logger = logger;
        }

        public IList<ApplicationUser> RegisteredUsers { get; set; } = new List<ApplicationUser>();
        public ApplicationUser CurrentUserProfile { get; set; }

        // Matching dependents of the members on screen, keyed by the member's id
        public ILookup<string, DependentMatch> MatchedDependents { get; private set; } =
            Enumerable.Empty<DependentMatch>().ToLookup(m => string.Empty);

        // No IC number, birth date or phone number: Super Users don't see those
        public record DependentMatch(string FullName, string Relationship);

        [BindProperty(SupportsGet = true)]
        public string SearchTerm { get; set; }

        [BindProperty(SupportsGet = true)]
        public string StatusFilter { get; set; }

        // Not named "Page": Razor Pages reserves that route value
        [BindProperty(SupportsGet = true)]
        public int PageNumber { get; set; } = 1;

        // All members matching the search and filter, not only those on screen
        public int TotalCount { get; private set; }
        public int TotalPages { get; private set; }

        public async Task OnGetAsync()
        {
            NormalizeFilters();

            // Get the currently logged-in Super User's personal record
            CurrentUserProfile = await _userManager.GetUserAsync(User);

            var query = GetFilteredUsersQuery();

            TotalCount = await query.CountAsync();
            TotalPages = Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));
            PageNumber = Math.Clamp(PageNumber, 1, TotalPages);

            // Pending first, then by name. Id keeps the order stable between pages.
            RegisteredUsers = await query
                .OrderBy(u => u.ApprovalStatus == ApprovedStatus || u.ApprovalStatus == RejectedStatus)
                .ThenBy(u => u.FullName)
                .ThenBy(u => u.Id)
                .Skip((PageNumber - 1) * PageSize)
                .Take(PageSize)
                .AsNoTracking()
                .ToListAsync();

            await LoadMatchedDependentsAsync();
        }

        // Only the last four digits are shown, as on the My Family page
        public string MaskIc(string icNumber)
        {
            if (string.IsNullOrEmpty(icNumber) || icNumber.Length < 4) return "••••";
            return "••••••-••-" + icNumber.Substring(icNumber.Length - 4);
        }

        private void NormalizeFilters()
        {
            SearchTerm = string.IsNullOrWhiteSpace(SearchTerm) ? null : SearchTerm.Trim();

            if (StatusFilter != PendingStatus && StatusFilter != ApprovedStatus && StatusFilter != RejectedStatus)
            {
                StatusFilter = AllFilter;
            }
        }

        private IQueryable<ApplicationUser> GetFilteredUsersQuery()
        {
            // Admin accounts are system logins, so they aren't listed as members
            var adminIds =
                from userRole in _context.UserRoles
                join role in _context.Roles on userRole.RoleId equals role.Id
                where role.Name == Roles.Admin
                select userRole.UserId;

            var query = ApplySearch(_context.Users.Where(u => !adminIds.Contains(u.Id)));

            return StatusFilter switch
            {
                // Anything not decided is shown as pending, so filter it that way
                PendingStatus => query.Where(u => u.ApprovalStatus != ApprovedStatus && u.ApprovalStatus != RejectedStatus),
                ApprovedStatus => query.Where(u => u.ApprovalStatus == ApprovedStatus),
                RejectedStatus => query.Where(u => u.ApprovalStatus == RejectedStatus),
                _ => query
            };
        }

        // A member matches on their own details, or on a dependent's name or IC number
        private IQueryable<ApplicationUser> ApplySearch(IQueryable<ApplicationUser> query)
        {
            if (SearchTerm == null) return query;

            var dependents = GetMatchingDependentsQuery();

            if (!TryGetNumber(out var number))
            {
                var name = SearchTerm.ToLower();
                return query.Where(u =>
                    (u.FullName != null && u.FullName.ToLower().Contains(name)) ||
                    dependents.Any(d => d.HeadUserId == u.Id));
            }

            // IC numbers are masked on this page, so only the whole number or the
            // visible last four digits can match. Matching any part would let
            // someone work out the hidden digits one search at a time.
            var isWholeIc = number.Length == 12;
            var isLastFour = number.Length == 4;

            return query.Where(u =>
                (isWholeIc && u.IcNumber.Replace("-", "").Replace(" ", "") == number) ||
                (isLastFour && u.IcNumber.EndsWith(number)) ||
                (u.PhoneNumber != null &&
                 u.PhoneNumber.Replace("-", "").Replace(" ", "").Replace("+60", "0").Contains(number)) ||
                dependents.Any(d => d.HeadUserId == u.Id));
        }

        // Call only when there is a search term.
        // Dependents' phone numbers are deliberately not searched.
        private IQueryable<Dependent> GetMatchingDependentsQuery()
        {
            if (TryGetNumber(out var number))
            {
                // Same IC rule as for members. Dependents' IC numbers are stored as digits only.
                var isWholeIc = number.Length == 12;
                var isLastFour = number.Length == 4;

                return _context.Dependents.Where(d =>
                    (isWholeIc && d.IcNumber == number) ||
                    (isLastFour && d.IcNumber.EndsWith(number)));
            }

            var name = SearchTerm.ToLower();
            var isLongEnough = name.Length >= MinDependentNameLength;

            return _context.Dependents.Where(d => isLongEnough && d.FullName.ToLower().Contains(name));
        }

        // True when the term is an IC or phone number, or part of one
        private bool TryGetNumber(out string number)
        {
            // 900101-14-5678 and 012-345 6789 are searched as plain digits
            number = SearchTerm.Replace("-", "").Replace(" ", "");
            if (number.StartsWith("+60")) number = "0" + number.Substring(3);

            return number.Length > 0 && number.All(char.IsAsciiDigit);
        }

        // One query for all the members on this page
        private async Task LoadMatchedDependentsAsync()
        {
            if (SearchTerm == null || RegisteredUsers.Count == 0) return;

            var userIds = RegisteredUsers.Select(u => u.Id).ToList();

            var found = await GetMatchingDependentsQuery()
                .Where(d => userIds.Contains(d.HeadUserId))
                .OrderBy(d => d.FullName)
                .ThenBy(d => d.Id)
                .Select(d => new { d.HeadUserId, d.FullName, d.Relationship })
                .ToListAsync();

            if (found.Count == 0) return;

            // Records who saw family members' names, without logging the search term
            _logger.LogInformation(
                "User {ViewerId} saw matching dependents of users {UserIds} in the member directory",
                _userManager.GetUserId(User),
                string.Join(", ", found.Select(f => f.HeadUserId).Distinct()));

            MatchedDependents = found.ToLookup(f => f.HeadUserId, f => new DependentMatch(f.FullName, f.Relationship));
        }
    }
}