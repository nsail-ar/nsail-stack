// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using NSail.Problems;

namespace NSail.Messaging.Runtime.Validation;

/// <summary>Turns a message's DataAnnotations, and an enum number no member defines, into the same Issues InputProblemBuilder emits,
/// so a field error reads identically whether a rule rejected it in the handler or an
/// attribute rejected it before the send — one vocabulary ("Required", "MaxLength") that the
/// UI translates by code, with the bounds carried as named arguments. An attribute outside
/// that vocabulary answers "Invalid" unless it names a code of its own
/// (<see cref="ICodedValidation"/>, or a <see cref="CodedValidationResult"/> for one case). The walk is the message's own members, plus whatever a
/// member opens to it with <see cref="ValidatedAttribute"/>.</summary>
public static class MessageValidator
{
    /// <summary>Throws when the message breaks a rule; does nothing when it is valid.</summary>
    public static void Guard(object? message)
    {
        Guard(message, null);
    }

    /// <summary>Throws when the message breaks a rule; does nothing when it is valid. An attribute
    /// reads <paramref name="services"/> through <see cref="ValidationContext.GetService"/>.</summary>
    public static void Guard(object? message, IServiceProvider? services)
    {
        if (message is not null && Validate(message, services) is { } problem)
        {
            throw new BusinessException(problem);
        }
    }

    /// <summary>The problem describing every broken rule, or null when the message is valid.</summary>
    public static Problem? Validate(object message)
    {
        return Validate(message, null);
    }

    /// <summary>The problem describing every broken rule, or null when the message is valid. An
    /// attribute reads <paramref name="services"/> through <see cref="ValidationContext.GetService"/>.</summary>
    public static Problem? Validate(object message, IServiceProvider? services)
    {
        ArgumentNullException.ThrowIfNull(message);

        var builder = new InputProblemBuilder<object>();

        return Walk(message, string.Empty, builder, services, null) ? builder.Build() : null;
    }

    /// <summary>The Issue the wire carries for one attribute that refused one field. Public
    /// because a screen draws the refusal itself before any send and must word it from THIS
    /// vocabulary rather than a second copy of it (<c>RefusalWords</c>, NSail.Components):
    /// one switch, so neither end can gain a code or an argument the other does not say.</summary>
    public static Issue IssueFor(ValidationAttribute attribute, string field)
    {
        return IssueFor(attribute, null, field);
    }

    /// <summary>The Issue the wire carries for one attribute that refused one field with
    /// <paramref name="result"/>: a <see cref="CodedValidationResult"/>'s code and arguments
    /// win over the attribute's.</summary>
    public static Issue IssueFor(ValidationAttribute attribute, ValidationResult? result, string field)
    {
        ArgumentNullException.ThrowIfNull(attribute);

        // Through the builder and not around it: the code, the English the untranslated end
        // falls back to and the arguments a catalog row interpolates are minted in one place,
        // and a thrown-away Problem is cheaper than keeping a second copy of them in step.
        var builder = new InputProblemBuilder<object>();

        Add(builder, attribute, result, field);

        return builder.Build().Issues![0];
    }

    // One routine for the message and for every model it takes this walk into
    // (ValidatedAttribute): the same annotations, the same codes, the same IValidatableObject
    // pass, with the field named by its path so the form still finds the input to draw under.
    static bool Walk(
        object model, string prefix, InputProblemBuilder<object> builder, IServiceProvider? services, HashSet<object>? walked)
    {
        var failed = false;

        foreach (var member in Plans.GetOrAdd(model.GetType(), Plan))
        {
            var property = member.Property;
            object? value = null;
            var read = false;
            ValidationContext? context = null;

            foreach (var attribute in member.Rules)
            {
                if (!read)
                {
                    value = property.GetValue(model);
                    read = true;
                }

                // GetValidationResult and not IsValid(value): a rule about two members reads
                // the second one off the context, and the one-argument overload hands it none
                // — so the wire would pass what the screen refuses. Built once per member, and
                // only for a member that declares something, since every message walks here.
                context ??= new ValidationContext(model, services, null) { MemberName = property.Name };

                var result = attribute.GetValidationResult(value, context);

                if (result == ValidationResult.Success)
                {
                    continue;
                }

                Add(builder, attribute, result, prefix + property.Name);
                failed = true;
            }

            if (member.Enum is { } shape)
            {
                if (!read)
                {
                    value = property.GetValue(model);
                    read = true;
                }

                if (value is not null && !shape.Defines(value))
                {
                    builder.AddOutOfRange(prefix + property.Name);
                    failed = true;
                }
            }

            if (member.Element is { } elementShape)
            {
                if (!read)
                {
                    value = property.GetValue(model);
                    read = true;
                }

                if (value is System.Collections.IEnumerable items)
                {
                    var at = 0;

                    foreach (var item in items)
                    {
                        if (item is not null && !elementShape.Defines(item))
                        {
                            builder.AddOutOfRange($"{prefix}{property.Name}[{at}]");
                            failed = true;
                        }

                        at++;
                    }
                }
            }

            if (!member.Validated)
            {
                continue;
            }

            if (!read)
            {
                value = property.GetValue(model);
            }

            if (value is null)
            {
                continue;
            }

            // Reference identity, and the set is born on the first nested member: two models
            // declaring each other would otherwise walk until the stack ran out, and a message
            // that nests nothing pays for none of this.
            walked ??= new HashSet<object>(ReferenceEqualityComparer.Instance) { model };

            // A collection member is walked element by element, named by its index in the path
            // shape NsForm already resolves ("Addresses[1].Street") — never as one model, which
            // is what a List<T>'s own properties (Count, Capacity) would be read as. A string is
            // an IEnumerable<char> and is never meant here.
            if (value is System.Collections.IEnumerable elements and not string)
            {
                var index = 0;

                foreach (var element in elements)
                {
                    if (element is not null && walked.Add(element))
                    {
                        failed |= Walk(element, $"{prefix}{property.Name}[{index}].", builder, services, walked);
                    }

                    index++;
                }

                continue;
            }

            if (!walked.Add(value))
            {
                continue;
            }

            failed |= Walk(value, $"{prefix}{property.Name}.", builder, services, walked);
        }

        if (model is IValidatableObject validatable)
        {
            foreach (var result in validatable.Validate(new ValidationContext(model, services, null)))
            {
                // A nested rule that names no member is about the member holding the model,
                // which is a real field; the message's own is about the form.
                var field = result.MemberNames.FirstOrDefault() is { Length: > 0 } named
                    ? prefix + named
                    : prefix.TrimEnd('.');

                builder.AddInvalid(field, result.ErrorMessage ?? string.Empty);
                failed = true;
            }
        }

        return failed;
    }

    // Per type and for the life of the process: the members that declare a rule or open a
    // model, with their attributes, so a send reads metadata once instead of every time.
    static readonly ConcurrentDictionary<Type, Member[]> Plans = new();

    static Member[] Plan(Type type)
    {
        var members = new List<Member>();

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var rules = property.GetCustomAttributes<ValidationAttribute>(inherit: true).ToArray();
            var validated = property.GetCustomAttribute<ValidatedAttribute>(inherit: true) is not null;

            var enumType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            var shape = enumType.IsEnum ? new EnumShape(enumType) : null;

            var element = ElementType(property.PropertyType) is { IsEnum: true } item ? new EnumShape(item) : null;

            if (rules.Length > 0 || validated || shape is not null || element is not null)
            {
                members.Add(new Member(property, rules, validated, shape, element));
            }
        }

        return members.ToArray();
    }

    sealed record Member(
        PropertyInfo Property, ValidationAttribute[] Rules, bool Validated, EnumShape? Enum, EnumShape? Element);

    // The enum a collection member carries, nullable elements included; null for anything else.
    static Type? ElementType(Type type)
    {
        if (type == typeof(string) || type.IsEnum)
        {
            return null;
        }

        var sequence = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? type
            : type.GetInterfaces().FirstOrDefault(
                i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));

        return sequence is null
            ? null
            : Nullable.GetUnderlyingType(sequence.GetGenericArguments()[0]) ?? sequence.GetGenericArguments()[0];
    }

    // The wire reads enum numbers, so a number no member names reaches the message: a plain enum
    // must be one of its members, a [Flags] one a combination of them.
    sealed class EnumShape
    {
        readonly Type _type;
        readonly bool _flags;
        readonly ulong _mask;

        public EnumShape(Type type)
        {
            _type = type;
            _flags = type.IsDefined(typeof(FlagsAttribute), inherit: false);

            foreach (var member in Enum.GetValues(type))
            {
                _mask |= Bits(member);
            }
        }

        public bool Defines(object value)
        {
            if (!_flags)
            {
                return Enum.IsDefined(_type, value);
            }

            return (Bits(value) & ~_mask) == 0;
        }

        static ulong Bits(object value)
        {
            var number = Convert.ToDecimal(value);

            return number < 0 ? unchecked((ulong)(long)number) : (ulong)number;
        }
    }

    static void Add(InputProblemBuilder<object> builder, ValidationAttribute attribute, ValidationResult? result, string field)
    {
        if (result is CodedValidationResult minted)
        {
            builder.AddInvalid(
                minted.Code, field, minted.ErrorMessage!, minted.Arguments);
            return;
        }

        switch (attribute)
        {
            case ICodedValidation coded:
                builder.AddInvalid(coded.Code, field, attribute.FormatErrorMessage(field), coded.Arguments);
                break;

            case RequiredAttribute:
                builder.AddRequired(field);
                break;

            case CompareAttribute:
                builder.AddInvalid("Mismatch", field, attribute.FormatErrorMessage(field));
                break;

            case StringLengthAttribute length:
                builder.AddMaxLength(field, length.MaximumLength);
                break;

            case MaxLengthAttribute max:
                builder.AddMaxLength(field, max.Length);
                break;

            case RangeAttribute range:
                builder.AddOutOfRange(field, range.Minimum, range.Maximum);
                break;

            case EmailAddressAttribute or PhoneAttribute or UrlAttribute or RegularExpressionAttribute:
                builder.AddInvalidFormat(field);
                break;

            default:
                builder.AddInvalid(field, attribute.FormatErrorMessage(field));
                break;
        }
    }
}
