// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;

namespace NSail.Components;

public partial class NsTextField
{
    const string CopyKey = "Components.NsTextField.Copy";
    const string CopiedKey = "Components.NsTextField.Copied";
    const string LoadingKey = "Common.Loading";

    IMask? _mask;
    string? _built;
    string? _copied;

    MudTextField<string>? _box;
    NsCamera? _camera;
    bool? _scans;
    string? _cameraFailure;
    bool _disposed;
    bool _readable;

    readonly string _suffixId = $"ns-suffix-{Guid.NewGuid():N}";
    Dictionary<string, object>? _describedFrom;
    Dictionary<string, object>? _described;

    [Inject]
    IJSRuntime JS { get; init; } = default!;

    [Inject]
    IServiceProvider Services { get; init; } = default!;

    // Text selects on focus; a masked field (a CUIT, a DNI) stays out, its caret
    // bookkeeping belongs to the vendor's mask engine.
    protected override bool SelectOnFocus => Mask is not { Length: > 0 };

    /// <summary>The shape the value is typed in, as a pattern in NSail's own vocabulary:
    /// <c>0</c> is a digit, <c>a</c> a letter, <c>*</c> either, and every other character is
    /// a literal the field draws and the user never types ("00.000.000",
    /// "00-00000000-0"). The pattern is presentation only — <b>what the model holds and what
    /// the server stores is the raw characters, with the literals stripped</b> — because the
    /// arithmetic (a CUIT's check digit) and every search run on clean values. Where the
    /// PATTERNS live is the consuming kit's knowledge; the mechanism is the Stack's.</summary>
    [Parameter]
    public string? Mask { get; set; }

    /// <summary>Text printed after the input and never typed — the fixed half of a value whose
    /// other half is the only question ("@acme.example" on a field that asks for a mail
    /// address's local part). It is presentation: <b>the bound value is what the user typed and
    /// nothing else</b>, so whoever prints a suffix is also whoever composes the whole value
    /// from it. Same seam as NsDurationField's Unit.</summary>
    [Parameter]
    public string? Suffix { get; set; }

    /// <summary>Prints the <see cref="Suffix"/> as words after the box instead of inside it, on
    /// the input's baseline and wrapping under the box where the row has no room for both, with
    /// the typed text right-aligned against it — for a fixed half too long for the box's end (a
    /// mail domain). The input keeps the suffix as its description, and its end slot stays free
    /// for <see cref="Copy"/>, <see cref="Camera"/> and the reading spinner.</summary>
    [Parameter]
    public bool SuffixOutside { get; set; }

    /// <summary>Draws a button at the box's end that puts the value on the clipboard — for a value
    /// shown once and carried elsewhere by hand (a generated password, a token, a link). The box
    /// stays typeable. The button turns into a check once the value is copied and back when the
    /// value changes, so the answer sits where the press was, never a toast. An empty box draws
    /// none. It takes the slot a <see cref="Suffix"/> would print in, so a box with both and a
    /// value draws the button.</summary>
    [Parameter]
    public bool Copy { get; set; }

    /// <summary>Floats the label always, whether or not there is text or focus. Off by default —
    /// the vendor already floats the label the moment either arrives, which is right for a plain
    /// field. A caller opts in only where the resting label itself is the problem —
    /// an address field's own is long enough to print straight through its permanent
    /// <see cref="Suffix"/> while the field is empty and untouched, and
    /// there the label has to float always, not on a value that may never come.</summary>
    [Parameter]
    public bool ShrinkLabel { get; set; }

    /// <summary>The key that commits what was typed, drawn as a key mark at the box's trailing
    /// edge while it is empty ("Enter" on a box a reader or a person ends with Enter). A reminder,
    /// not a claim: the field answers the key through OnCommit whether or not it is drawn.</summary>
    [Parameter]
    public string? KeyHint { get; set; }

    /// <summary>Draws a button at the box's end that reads a barcode or a QR with the device's
    /// camera and enters it the way a reader's burst does — written to the box and committed as
    /// by Enter, through <c>OnCommit</c>. Only where the browser has its own
    /// <c>BarcodeDetector</c> (Android Chrome): elsewhere no button is drawn and the box is what
    /// it was. A refused or missing camera is said under the box, which stays typeable. It takes
    /// the slot a <see cref="Suffix"/> would print in; a <see cref="Copy"/> with a value keeps
    /// it.</summary>
    [Parameter]
    public bool Camera { get; set; }

    /// <summary>The caller's read is out — a scan box's search, say. Once it has been out as
    /// long as a lookup waits, the box's end shows the house's one spinner, the lookup's own, in
    /// place of the <see cref="KeyHint"/> mark or a <see cref="Suffix"/>, and beside a
    /// <see cref="Camera"/> or <see cref="Copy"/> button, never over it. A read that ends sooner
    /// draws nothing.</summary>
    [Parameter]
    public bool Reading { get; set; }

    // Built on the first render that watches it, never on the way out: a field torn down unrendered
    // (a static or prerendered page) is disposed after its scope, which can no longer resolve.
    SpinnerWait? _spinner;

    SpinnerWait Spinner => _spinner ??= new(Services, () => Reading, () => InvokeAsync(StateHasChanged));

    bool ShowsSpinner => Reading && Spinner.Due;

    // A box whose caller passes Reading at all is wrapped from its first render, read out or
    // not, so a read going out never rebuilds the input under the cursor of a reader's burst.
    bool IsBoxed => KeyHint is { Length: > 0 } || _readable;

    bool HoldsEnd => CanCopy || CanScan;

    bool IsOutside => SuffixOutside && Suffix is { Length: > 0 };

    bool ShowsSuffix => Suffix is { Length: > 0 } && !IsOutside && !HoldsEnd && !ShowsSpinner;

    bool CanCopy => Copy && !string.IsNullOrEmpty(Value);

    bool CanScan => Camera && _scans == true && !CanCopy && !IsDisabled && !IsReadOnly;

    bool IsCopied => CanCopy && _copied == Value;

    EventCallback<MouseEventArgs> CopyClick => CanCopy ? EventCallback.Factory.Create<MouseEventArgs>(this, CopyValue) : default;

    string? GetCopyIcon()
    {
        if (!CanCopy)
        {
            return null;
        }

        return IsCopied ? NsIcons.Check.Markup : NsIcons.ContentCopy.Markup;
    }

    string? GetCopyLabel()
    {
        return CanCopy ? Strings.Translate(IsCopied ? CopiedKey : CopyKey) : null;
    }

    async Task CopyValue()
    {
        if (!CanCopy)
        {
            return;
        }

        try
        {
            await JS.InvokeVoidAsync("navigator.clipboard.writeText", Value);
            _copied = Value;
        }
        catch (Exception failure) when (failure is JSException or InvalidOperationException or ObjectDisposedException)
        {
            // A browser that refuses the clipboard (an http origin that is not localhost, a
            // Permissions-Policy) must not take the page and the value shown once with it: the
            // button stays unchecked and the box, which selects its value on focus, still copies.
        }
    }

    EventCallback<MouseEventArgs> EndClick
    {
        get
        {
            if (CanCopy)
            {
                return CopyClick;
            }

            return CanScan ? EventCallback.Factory.Create<MouseEventArgs>(this, OpenCamera) : default;
        }
    }

    string? GetEndIcon()
    {
        return CanScan ? NsIcons.BarcodeScanner.Markup : GetCopyIcon();
    }

    string? GetEndLabel()
    {
        return CanScan ? _camera?.Label : GetCopyLabel();
    }

    string? GetHelperText()
    {
        return _cameraFailure ?? Helper;
    }

    // A refusal already standing takes the helper line whole (NsFieldHelper), so the camera's
    // answer to the press takes the refusal's place until the next keystroke.
    protected override string? GetErrorText()
    {
        var refusal = base.GetErrorText();

        return refusal is { Length: > 0 } && _cameraFailure is not null ? _cameraFailure : refusal;
    }

    public override Task SetParametersAsync(ParameterView parameters)
    {
        _readable |= parameters.TryGetValue<bool>(nameof(Reading), out _);

        return base.SetParametersAsync(parameters);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);

        Spinner.Watch();

        if (Camera && _scans is null && _camera is not null)
        {
            _scans = await _camera.CanScanAsync();
            if (_scans == true)
            {
                StateHasChanged();
            }
        }
    }

    void OpenCamera()
    {
        _cameraFailure = null;
        _camera?.Open();
    }

    void Failed(string failure)
    {
        _cameraFailure = failure;
    }

    Task Entered(string code)
    {
        return EnterWhole(code);
    }

    // The button that opened the camera sat under it, so every way out hands the cursor to the
    // box: after a read as after a reader's burst (ui/focus.md), and after a close or a failure
    // so the next code can be typed or scanned. A screen that re-keys its box per entry gives
    // the next one the cursor itself.
    async Task FocusBox()
    {
        try
        {
            if (_box is not null && !_disposed)
            {
                await _box.FocusAsync();
            }
        }
        catch (Exception failure) when (failure is JSException or InvalidOperationException or ObjectDisposedException or TaskCanceledException)
        {
            // The box went with its entry: the screen's next one takes the cursor on its own.
        }
    }

    protected override void DisposeCore()
    {
        _disposed = true;
        _spinner?.Dispose();
        base.DisposeCore();
    }

    bool IsKeyed => KeyHint is { Length: > 0 } && string.IsNullOrEmpty(GetDisplay()) && !ShowsSpinner;

    string GetBoxClasses()
    {
        return new NsClassBuilder("ns-search-box")
            .Add(IsOutside ? null : GrowClass)
            .Add("ns-search-keyed", IsKeyed)
            .Add("ns-search-scans", CanScan)
            .Add("ns-search-reading", ShowsSpinner)
            .Add("ns-search-held", ShowsSpinner && HoldsEnd)
            .ToString();
    }

    string GetRowClasses()
    {
        return new NsClassBuilder("ns-suffix-row")
            .Add(GrowClass)
            .Add("ns-suffix-disabled", IsDisabled)
            .ToString();
    }

    string? GetFieldClasses()
    {
        var classes = new NsClassBuilder()
            .Add("ns-camera-field", CanScan)
            .Add("ns-suffix-typed", IsOutside)
            .ToString();

        return classes.Length > 0 ? classes : null;
    }

    // The suffix outside the box is a sibling no input reference reaches, so the input names it
    // ahead of any refusal it is described by. Held until the base set or the mode changes, for
    // InputAttributes' reason.
    Dictionary<string, object> GetInputAttributes()
    {
        var attributes = InputAttributes;

        if (!IsOutside)
        {
            return attributes;
        }

        if (!ReferenceEquals(_describedFrom, attributes))
        {
            _describedFrom = attributes;
            _described = new Dictionary<string, object>(attributes)
            {
                ["aria-describedby"] = attributes.TryGetValue("aria-describedby", out var refusal) ? $"{_suffixId} {refusal}" : _suffixId,
            };
        }

        return _described!;
    }

    string? GetBoxStyle()
    {
        return IsKeyed ? $"--ns-search-key-chars: {KeyHint!.Length}" : null;
    }

    IMask? GetMask()
    {
        // Rebuilt only when the pattern itself changes: the vendor compares its Mask
        // parameter by reference and a fresh instance every render reads as a change.
        if (_built != Mask)
        {
            _built = Mask;
            _mask = Mask is { Length: > 0 } pattern ? new PatternMask(pattern) : null;
        }

        return _mask;
    }

    // The vendor's masked field reports its text WITH the literals in it, so the value going
    // down is formatted and the value coming back up is stripped. Both directions run
    // through the pattern, so a stored value that still carries old delimiters displays
    // right and is saved clean the next time it is touched.
    string? GetDisplay()
    {
        return Mask is { Length: > 0 } pattern ? Format(Strip(Value, pattern), pattern) : Value;
    }

    Task OnTextChanged(string? text)
    {
        _cameraFailure = null;

        return SetValue(Mask is { Length: > 0 } pattern ? Strip(text, pattern) : text);
    }

    static bool IsInput(char token)
    {
        return token is '0' or 'a' or '*';
    }

    static string? Strip(string? text, string pattern)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var literals = pattern.Where(token => !IsInput(token)).ToHashSet();
        var stripped = new StringBuilder(text.Length);

        foreach (var character in text)
        {
            if (!literals.Contains(character))
            {
                stripped.Append(character);
            }
        }

        return stripped.ToString();
    }

    static string? Format(string? raw, string pattern)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return raw;
        }

        var text = new StringBuilder(pattern.Length);
        var next = 0;

        foreach (var token in pattern)
        {
            if (next >= raw.Length)
            {
                break;
            }

            text.Append(IsInput(token) ? raw[next++] : token);
        }

        // Longer than the pattern allows for: kept whole rather than truncated, so a value
        // the mask cannot express is visible instead of silently cut in half.
        if (next < raw.Length)
        {
            text.Append(raw[next..]);
        }

        return text.ToString();
    }
}
