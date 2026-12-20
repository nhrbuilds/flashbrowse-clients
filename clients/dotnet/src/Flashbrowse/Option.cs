using System.Diagnostics.CodeAnalysis;

namespace Flashbrowse;

/// <summary>
/// A value that the caller may leave out entirely, which is not the same as a
/// value set to nothing.
/// </summary>
/// <remarks>
/// <para>
/// The native CLI tells <c>--section</c> apart from <c>--section=</c>, so the
/// client must be able to render "this option is unset, write nothing" and
/// "this option is set to the empty string, write it joined". A nullable value
/// type cannot express that difference for strings: <see langword="null"/>
/// already means unset. Every optional field of this package's option classes
/// is an <see cref="Option{T}"/>, which carries the difference.
/// </para>
/// <para>
/// Assigning a value sets it: <c>Section = "intro"</c> and
/// <c>Section = Option.Of("")</c> both render. <c>default(Option&lt;string&gt;)</c>
/// is unset, and assigning <see langword="null"/> is treated as unset, so a
/// caller can pass a possibly-null string without a branch.
/// </para>
/// </remarks>
/// <typeparam name="T">The value's type.</typeparam>
[SuppressMessage(
    "Design",
    "CA1000:Do not declare static members on generic types",
    Justification = "Option.Of and Option.Unset are the documented way to set and clear an option, and a static factory is what a caller reads best.")]
[SuppressMessage(
    "Naming",
    "CA1716:Identifiers should not match keywords",
    Justification = "Option is the name this package documents and the one its callers write; renaming it would break the published surface.")]
public readonly struct Option<T>
{
    /// <summary>The value, or <see langword="default"/> when nothing is set.</summary>
    private readonly T _value;

    /// <summary>Initializes a new instance of the <see cref="Option{T}"/> struct that holds a value.</summary>
    /// <param name="value">The value to hold.</param>
    private Option(T value)
    {
        _value = value;
        HasValue = true;
    }

    /// <summary>Gets a value indicating whether anything is set.</summary>
    public bool HasValue { get; }

    /// <summary>Gets the held value; it is <see langword="default"/> when nothing is set.</summary>
    public T Value => _value;

    /// <summary>Gets the value that renders nothing.</summary>
    /// <returns>An unset option.</returns>
    public static Option<T> Unset => default;

    /// <summary>Sets a value, including an empty string or a zero count.</summary>
    /// <param name="value">The value to hold.</param>
    /// <returns>An option that holds <paramref name="value"/>.</returns>
    public static Option<T> Of(T value) => new(value);

    /// <summary>Sets a value by assignment, treating <see langword="null"/> as unset.</summary>
    /// <param name="value">The value to hold, or <see langword="null"/>.</param>
    public static implicit operator Option<T>(T? value) =>
        value is null ? default : new Option<T>(value);

    /// <summary>Reads the held value when anything is set.</summary>
    /// <param name="value">The held value.</param>
    /// <returns><see langword="true"/> when anything is set.</returns>
    public bool TryGet(out T value)
    {
        value = _value;
        return HasValue;
    }

    /// <summary>Renders the option the way this package prints it.</summary>
    /// <returns>The held value, or an empty marker when nothing is set.</returns>
    public override string ToString() => HasValue ? $"{_value}" : "<unset>";
}

/// <summary>
/// Builders for the <see cref="Option{T}"/> values the option classes accept.
/// </summary>
public static class Options
{
    /// <summary>Sets a value, so <c>Options.Set("")</c> renders an empty value.</summary>
    /// <typeparam name="T">The value's type.</typeparam>
    /// <param name="value">The value to set.</param>
    /// <returns>An option that holds <paramref name="value"/>.</returns>
    public static Option<T> Set<T>(T value) => Option<T>.Of(value);
}
