#nullable disable
using System;
using System.Linq;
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

namespace MosqueRegistrationApp.Pages.SuperUser.Dependents
{
    // Adds a dependent (no id in the URL) or edits one (with an id)
    [Authorize]
    public class EditModel : PageModel
    {
        private static readonly Regex IcPattern = new Regex(@"^[0-9]{12}$");
        private static readonly Regex PhonePattern = new Regex(@"^\+?[0-9][0-9 \-]{6,18}$");

        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly ILogger<EditModel> _logger;

        public EditModel(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            ILogger<EditModel> logger)
        {
            _context = context;
            _userManager = userManager;
            _logger = logger;
        }

        [BindProperty]
        public InputModel Input { get; set; }

        public bool IsNew { get; private set; }

        public DateTime Today => DateTime.UtcNow.AddHours(8).Date; // Malaysia time

        [TempData]
        public string DependentMessage { get; set; }

        // Only these fields can be posted. The owner is never taken from the form.
        public class InputModel
        {
            public string FullName { get; set; }
            public string IcNumber { get; set; }
            public string Relationship { get; set; }
            public DateTime? DateOfBirth { get; set; }
            public string PhoneNumber { get; set; }
            public bool ConfirmConsent { get; set; }
        }

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            IsNew = id == null;

            if (IsNew)
            {
                Input = new InputModel();
                return Page();
            }

            var dependent = await FindOwnAsync(id.Value);
            if (dependent == null) return NotFound();

            Input = new InputModel
            {
                FullName = dependent.FullName,
                IcNumber = dependent.IcNumber,
                Relationship = dependent.Relationship,
                DateOfBirth = dependent.DateOfBirth,
                PhoneNumber = dependent.PhoneNumber
            };

            return Page();
        }

        public async Task<IActionResult> OnPostAsync(int? id)
        {
            IsNew = id == null;
            Input ??= new InputModel();

            Dependent dependent = null;
            if (!IsNew)
            {
                dependent = await FindOwnAsync(id.Value);
                if (dependent == null) return NotFound();
            }

            // All rules are checked below and reported as resource keys,
            // so that every message can be translated
            ModelState.Clear();
            Normalize();
            await ValidateAsync(dependent);
            if (!ModelState.IsValid) return Page();

            var now = DateTime.UtcNow;
            var userId = _userManager.GetUserId(User);

            if (IsNew)
            {
                dependent = new Dependent
                {
                    HeadUserId = userId,
                    ConsentConfirmedAtUtc = now,
                    CreatedAtUtc = now
                };
                _context.Dependents.Add(dependent);
            }
            else
            {
                dependent.UpdatedAtUtc = now;
            }

            dependent.FullName = Input.FullName;
            dependent.IcNumber = Input.IcNumber;
            dependent.Relationship = Input.Relationship;
            dependent.DateOfBirth = Input.DateOfBirth.Value.Date;
            dependent.PhoneNumber = Input.PhoneNumber;

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex)
            {
                // For example, the same IC number saved by another request a moment earlier
                _logger.LogWarning(ex, "User {UserId} could not save a dependent", userId);
                ModelState.AddModelError(string.Empty, "ErrorSaveFailed");
                return Page();
            }

            _logger.LogInformation(
                "User {UserId} saved dependent {DependentId} (new: {IsNew})",
                userId, dependent.Id, IsNew);

            DependentMessage = IsNew ? "MessageAdded" : "MessageUpdated";
            return RedirectToPage("./Index");
        }

        // Returns the record only if it belongs to the signed-in member
        private Task<Dependent> FindOwnAsync(int id)
        {
            var userId = _userManager.GetUserId(User);
            return _context.Dependents.FirstOrDefaultAsync(d => d.Id == id && d.HeadUserId == userId);
        }

        private void Normalize()
        {
            Input.FullName = Input.FullName?.Trim();
            Input.PhoneNumber = string.IsNullOrWhiteSpace(Input.PhoneNumber) ? null : Input.PhoneNumber.Trim();

            // Accepts 900101-14-5678 or 900101145678
            Input.IcNumber = new string((Input.IcNumber ?? string.Empty)
                .Where(c => c != '-' && !char.IsWhiteSpace(c))
                .ToArray());
        }

        private async Task ValidateAsync(Dependent existing)
        {
            if (string.IsNullOrEmpty(Input.FullName) || Input.FullName.Length > 150)
            {
                ModelState.AddModelError("Input.FullName", "ErrorFullName");
            }

            if (!DependentRelationships.All.Contains(Input.Relationship))
            {
                ModelState.AddModelError("Input.Relationship", "ErrorRelationship");
            }

            if (Input.DateOfBirth == null
                || Input.DateOfBirth.Value.Date > Today
                || Input.DateOfBirth.Value.Year < 1900)
            {
                ModelState.AddModelError("Input.DateOfBirth", "ErrorDateOfBirth");
            }

            if (Input.PhoneNumber != null && !PhonePattern.IsMatch(Input.PhoneNumber))
            {
                ModelState.AddModelError("Input.PhoneNumber", "ErrorPhoneNumber");
            }

            if (existing == null && !Input.ConfirmConsent)
            {
                ModelState.AddModelError("Input.ConfirmConsent", "ErrorConsent");
            }

            if (!IcPattern.IsMatch(Input.IcNumber))
            {
                ModelState.AddModelError("Input.IcNumber", "ErrorIcFormat");
            }
            else if (existing == null || existing.IcNumber != Input.IcNumber)
            {
                // One IC number can't be a dependent twice, or a dependent and an account holder.
                // The message doesn't say which, to avoid revealing who is registered.
                var icNumber = Input.IcNumber;
                var taken = await _context.Dependents.AnyAsync(d => d.IcNumber == icNumber)
                    || await _context.Users.AnyAsync(u => u.IcNumber == icNumber);

                if (taken)
                {
                    ModelState.AddModelError("Input.IcNumber", "ErrorIcUnavailable");
                }
            }
        }
    }
}