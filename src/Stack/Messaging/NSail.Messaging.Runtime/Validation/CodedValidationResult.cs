// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.ComponentModel.DataAnnotations;

namespace NSail.Messaging.Runtime.Validation;

/// <summary>A refusal that names its own problem code and arguments, preferred at both ends
/// (<see cref="MessageValidator.IssueFor(ValidationAttribute, ValidationResult?, string)"/>)
/// over the attribute's: a rule whose refusal depends on another member of the model says
/// which case it refused, where the attribute, cached per type, can hold no case.</summary>
public sealed class CodedValidationResult : ValidationResult
{
    public CodedValidationResult(
        string code,
        string errorMessage,
        IEnumerable<string>? memberNames = null,
        IReadOnlyDictionary<string, string>? arguments = null)
        : base(errorMessage, memberNames)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        // GetValidationResult swaps a result with no message for a plain one of the
        // attribute's, which would drop the code before either end reads it.
        ArgumentException.ThrowIfNullOrEmpty(errorMessage);

        Code = code;
        Arguments = arguments;
    }

    public string Code { get; }

    /// <summary>Values the catalog's sentence names as tokens, as
    /// <see cref="ICodedValidation.Arguments"/>.</summary>
    public IReadOnlyDictionary<string, string>? Arguments { get; }
}
