#nullable disable
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace MosqueRegistrationApp.Models
{
    // A family member listed under a registered member's account.
    // Dependents don't sign in.
    [Index(nameof(IcNumber), IsUnique = true)]
    public class Dependent
    {
        public int Id { get; set; }

        // Required, so deleting the member also deletes their dependents
        [Required]
        public string HeadUserId { get; set; }

        [ForeignKey(nameof(HeadUserId))]
        public ApplicationUser HeadUser { get; set; }

        [Required, MaxLength(150)]
        public string FullName { get; set; }

        // MyKad or MyKid number, digits only
        [Required, MaxLength(12)]
        public string IcNumber { get; set; }

        // One of DependentRelationships.All
        [Required, MaxLength(30)]
        public string Relationship { get; set; }

        [Column(TypeName = "date")]
        public DateTime DateOfBirth { get; set; }

        [MaxLength(20)]
        public string PhoneNumber { get; set; }

        // When the member confirmed they may share this person's details
        public DateTime ConsentConfirmedAtUtc { get; set; }

        public DateTime CreatedAtUtc { get; set; }

        public DateTime? UpdatedAtUtc { get; set; }
    }

    public static class DependentRelationships
    {
        // Stored values. Each needs a "Relationship{Value}" entry in the resource files.
        public static readonly IReadOnlyList<string> All = new[]
        {
            "Spouse", "Child", "Father", "Mother", "FatherInLaw",
            "MotherInLaw", "Grandchild", "Sibling", "Other"
        };
    }
}