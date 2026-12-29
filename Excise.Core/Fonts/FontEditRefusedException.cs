using System;

namespace Excise.Core.Fonts;

/// <summary>Why a font program is not edited. The message goes into the redaction report.</summary>
internal sealed class FontEditRefusedException(string reason) : Exception(reason);
