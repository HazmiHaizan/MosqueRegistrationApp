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

namespace MosqueRegistrationApp.Pages.Admin
{
    // Read-only list of one member's dependents, for administrators
    [Authorize(Roles = Roles.Admin)]
    public class DependentsModel : PageModel
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly ILogger<DependentsModel> _logger;

        public DependentsModel(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            ILogger<DependentsModel> logger)
        {
            _context = context;
            _userManager = userManager;
            _logger = logger;
        }

        public ApplicationUser Member { get; private set; }

        public IList<DependentRow> Household { get; private set; } = new List<DependentRow>();

        public class DependentRow
        {
            public Dependent Person { get; set; }

            // True when an account is registered with the same IC number
            public bool HasOwnAccount { get; set; }

            public string AccountStatus { get; set; }
        }

        public async Task<IActionResult> OnGetAsync(string id)
        {
            if (string.IsNullOrEmpty(id)) return NotFound();

            Member = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
            if (Member == null) return NotFound();

            var dependents = await _context.Dependents
                .AsNoTracking()
                .Where(d => d.HeadUserId == id)
                .OrderBy(d => d.DateOfBirth)
                .ThenBy(d => d.Id)
                .ToListAsync();

            // One query finds every dependent who also has an account
            var icNumbers = dependents.Select(d => d.IcNumber).ToList();
            var accounts = await _context.Users
                .AsNoTracking()
                .Where(u => icNumbers.Contains(u.IcNumber))
                .Select(u => new { u.IcNumber, u.ApprovalStatus })
                .ToListAsync();

            // IC numbers are unique among accounts
            var statusByIc = accounts.ToDictionary(a => a.IcNumber, a => a.ApprovalStatus);

            Household = dependents
                .Select(d => new DependentRow
                {
                    Person = d,
                    HasOwnAccount = statusByIc.ContainsKey(d.IcNumber),
                    AccountStatus = statusByIc.GetValueOrDefault(d.IcNumber)
                })
                .ToList();

            // Records who looked at family members' personal data
            _logger.LogInformation(
                "Admin {AdminId} viewed the dependents of user {UserId}",
                _userManager.GetUserId(User), id);

            return Page();
        }

        public int AgeOf(DateTime dateOfBirth)
        {
            var today = DateTime.UtcNow.AddHours(8).Date; // Malaysia time
            var age = today.Year - dateOfBirth.Year;
            if (dateOfBirth.Date > today.AddYears(-age)) age--;
            return age;
        }
    }
}