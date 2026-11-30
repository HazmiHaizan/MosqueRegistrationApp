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
using MosqueRegistrationApp.Data;
using MosqueRegistrationApp.Models;

namespace MosqueRegistrationApp.Pages.SuperUser
{
    [Authorize(Roles = "Admin,SuperUser")]
    public class MemberDirectoryModel : PageModel
    {
        public const int PageSize = 20;

        private const string AllFilter = "All";
        private const string PendingStatus = "Pending";
        private const string ApprovedStatus = "Approved";
        private const string RejectedStatus = "Rejected";

        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;

        public MemberDirectoryModel(ApplicationDbContext context, UserManager<ApplicationUser> userManager)
        {
            _context = context;
            _userManager = userManager;
        }

        public IList<ApplicationUser> RegisteredUsers { get; set; } = new List<ApplicationUser>();
        public ApplicationUser CurrentUserProfile { get; set; }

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

        private IQueryable<ApplicationUser> ApplySearch(IQueryable<ApplicationUser> query)
        {
            if (SearchTerm == null) return query;

            // 900101-14-5678 and 012-345 6789 are searched as plain digits
            var number = SearchTerm.Replace("-", "").Replace(" ", "");
            if (number.StartsWith("+60")) number = "0" + number.Substring(3);

            if (number.Length == 0 || !number.All(char.IsAsciiDigit))
            {
                var name = SearchTerm.ToLower();
                return query.Where(u => u.FullName != null && u.FullName.ToLower().Contains(name));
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
                 u.PhoneNumber.Replace("-", "").Replace(" ", "").Replace("+60", "0").Contains(number)));
        }
    }
}