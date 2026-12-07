// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.ComponentModel.DataAnnotations;
using NSail.Dates;
using NSail.Messaging.Runtime.Validation;

namespace NSail.Messaging.Runtime.Tests;

// The seam that lets a house attribute be worded from the catalog at both ends: MessageValidator
// mints the Issue the wire carries, and a code of the attribute's own is what a screen and a
// server refusal both resolve ("Problems.{Code}.{field}", then "Problems.{Code}"). Without it an
// attribute outside the BCL vocabulary lands on the generic "Invalid" and its raw ErrorMessage
// reaches the eye in whatever language it was written in.
public sealed class CodedValidationTests
{
    sealed class Birth
    {
        [NotFuture]
        public DateOnly? On { get; set; }
    }

    sealed class Moment
    {
        [NotFuture]
        public DateTime? At { get; set; }
    }

    sealed class Zoned
    {
        [NotFuture]
        public DateTimeOffset? At { get; set; }
    }

    sealed class Sized
    {
        [MaxLength(3)]
        public string? Code { get; set; }
    }

    sealed class Party
    {
        public string? Country { get; set; }

        [CountryTaxId]
        public string? TaxId { get; set; }
    }

    // One attribute whose refusal depends on another member: it names the case on the result,
    // since the instance is cached per type and can hold none.
    [AttributeUsage(AttributeTargets.Property)]
    sealed class CountryTaxIdAttribute : ValidationAttribute, ICodedValidation
    {
        public CountryTaxIdAttribute()
            : base("The field {0} is not a tax id.")
        {
        }

        public string Code
        {
            get { return "InvalidTaxId"; }
        }

        public IReadOnlyDictionary<string, string>? Arguments
        {
            get { return new Dictionary<string, string> { ["kind"] = "any" }; }
        }

        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            if (value is not string text || text.All(char.IsAsciiDigit))
            {
                return ValidationResult.Success;
            }

            return validationContext.ObjectInstance is Party { Country: "UY" }
                ? new CodedValidationResult(
                    "InvalidRuc", "The RUC is 12 digits.", null, new Dictionary<string, string> { ["digits"] = "12" })
                : new ValidationResult(FormatErrorMessage(validationContext.DisplayName));
        }
    }

    [Fact]
    public void AResultCodedRefusal_GoesOnTheWireWithTheResultsCodeAndArguments()
    {
        var problem = MessageValidator.Validate(new Party { Country = "UY", TaxId = "abc" });

        Assert.NotNull(problem);

        var issue = Assert.Single(problem.Issues!);

        Assert.Equal("InvalidRuc", issue.Code);
        Assert.Equal("TaxId", issue.Source);
        Assert.Equal("12", issue.Arguments!["digits"]);
        Assert.Equal("TaxId", issue.Arguments!["field"]);
        Assert.False(issue.Arguments!.ContainsKey("kind"));
    }

    [Fact]
    public void AResultWithNoCodeOfItsOwn_IsWordedByTheAttributesCodeAndArguments()
    {
        var problem = MessageValidator.Validate(new Party { Country = "AR", TaxId = "abc" });

        Assert.NotNull(problem);

        var issue = Assert.Single(problem.Issues!);

        Assert.Equal("InvalidTaxId", issue.Code);
        Assert.Equal("any", issue.Arguments!["kind"]);
    }

    // Nothing about a refusal is held on the cached attribute: two models of one type,
    // validated at once, each carry the code their own case minted.
    [Fact]
    public void TwoModelsOfOneType_RefusedUnderDifferentCodes_EachCarryTheirOwn()
    {
        var models = Enumerable.Range(0, 200)
            .Select(i => new Party { Country = i % 2 == 0 ? "UY" : "AR", TaxId = "abc" })
            .ToArray();

        var codes = new string[models.Length];

        Parallel.For(0, models.Length, i => codes[i] = Assert.Single(MessageValidator.Validate(models[i])!.Issues!).Code);

        for (var i = 0; i < models.Length; i++)
        {
            Assert.Equal(i % 2 == 0 ? "InvalidRuc" : "InvalidTaxId", codes[i]);
        }
    }

    [Fact]
    public void IssueFor_PrefersTheResultsCode_AndKeepsTheAttributesWithoutOne()
    {
        var attribute = new CountryTaxIdAttribute();

        Assert.Equal(
            "InvalidRuc",
            MessageValidator.IssueFor(attribute, new CodedValidationResult("InvalidRuc", "The RUC is 12 digits."), "TaxId").Code);
        Assert.Equal("InvalidTaxId", MessageValidator.IssueFor(attribute, new ValidationResult("no"), "TaxId").Code);
        Assert.Equal("InvalidTaxId", MessageValidator.IssueFor(attribute, "TaxId").Code);
    }

    [Fact]
    public void NoDate_Passes()
    {
        Assert.Null(MessageValidator.Validate(new Birth { On = null }));
    }

    [Fact]
    public void Today_Passes()
    {
        Assert.Null(MessageValidator.Validate(new Birth { On = BusinessDate.Today }));
    }

    [Fact]
    public void Yesterday_Passes()
    {
        Assert.Null(MessageValidator.Validate(new Birth { On = BusinessDate.Today.AddDays(-1) }));
    }

    [Fact]
    public void Tomorrow_IsRefused_NamingTheFieldAndTheCode()
    {
        var problem = MessageValidator.Validate(new Birth { On = BusinessDate.Today.AddDays(1) });

        Assert.NotNull(problem);
        Assert.Equal("InvalidModel", problem.Code);

        var issue = Assert.Single(problem.Issues!);

        Assert.Equal("NotFuture", issue.Code);
        Assert.Equal("On", issue.Source);
    }

    [Fact]
    public void ADateTime_LaterToday_Passes_AndTomorrowDoesNot()
    {
        var midnight = BusinessDate.Today.ToDateTime(TimeOnly.MinValue);

        Assert.Null(MessageValidator.Validate(new Moment { At = midnight.AddHours(23) }));
        Assert.NotNull(MessageValidator.Validate(new Moment { At = midnight.AddDays(1) }));
    }

    [Fact]
    public void ADateTimeOffset_IsReadOnTheHostsOwnCalendar()
    {
        var midnight = BusinessDate.Today.ToDateTime(TimeOnly.MinValue);

        Assert.Null(MessageValidator.Validate(new Zoned { At = new DateTimeOffset(midnight) }));
        Assert.NotNull(MessageValidator.Validate(new Zoned { At = new DateTimeOffset(midnight.AddDays(1)) }));
    }

    // Non-vacuity for the switch arm's placement: an attribute that is NOT coded keeps landing
    // on the vocabulary it already had.
    [Fact]
    public void AnUncodedAttribute_KeepsItsOwnCode()
    {
        var problem = MessageValidator.Validate(new Sized { Code = "abcd" });

        Assert.NotNull(problem);

        var issue = Assert.Single(problem.Issues!);

        Assert.Equal("MaxLength", issue.Code);
        Assert.Equal("Code", issue.Source);
    }

    [Fact]
    public void TheGuard_ThrowsOnAFutureDate_AndSaysNothingOnAPastOne()
    {
        MessageValidator.Guard(new Birth { On = BusinessDate.Today });

        var exception = Assert.Throws<BusinessException>(
            () => MessageValidator.Guard(new Birth { On = BusinessDate.Today.AddDays(1) }));

        Assert.Equal("InvalidModel", exception.Code);
        Assert.Equal(400, exception.Status);
    }
}
