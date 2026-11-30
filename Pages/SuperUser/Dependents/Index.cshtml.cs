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

namespace MosqueRegistrationApp.Pages.SuperUser.Dependents
{
    [Authorize]
    public class IndexModel : PageModel
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly ILogger<IndexModel> _logger;

        public IndexModel(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            ILogger<IndexModel> logger)
        {
            _context = context;
            _userManager = userManager;
            _logger = logger;
        }

        public IList<Dependent> Household { get; private set; } = new List<Dependent>();

        // Resource key of the message to show after a redirect
        [TempData]
        public string DependentMessage { get; set; }

        public async Task OnGetAsync()
        {
            var userId = _userManager.GetUserId(User);

            Household = await _context.Dependents
                .AsNoTracking()
                .Where(d => d.HeadUserId == userId)
                .OrderBy(d => d.DateOfBirth)
                .ThenBy(d => d.Id)
                .ToListAsync();
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            var userId = _userManager.GetUserId(User);

            // The owner check stops a member removing someone else's record by changing the id
            var dependent = await _context.Dependents
                .FirstOrDefaultAsync(d => d.Id == id && d.HeadUserId == userId);
            if (dependent == null) return NotFound();

            _context.Dependents.Remove(dependent);
            await _context.SaveChangesAsync();

            _logger.LogInformation("User {UserId} removed dependent {DependentId}", userId, id);

            DependentMessage = "MessageRemoved";
            return RedirectToPage();
        }

        // Only the last four digits are shown in the list
        public string MaskIc(string icNumber)
        {
            if (string.IsNullOrEmpty(icNumber) || icNumber.Length < 4) return "••••";
            return "••••••-••-" + icNumber.Substring(icNumber.Length - 4);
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