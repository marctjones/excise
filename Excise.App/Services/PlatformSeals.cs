using System;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using Excise.Core.Signatures;

namespace Excise.App.Services;

/// <summary>
/// The seals DocuSign and Acrobat Sign put on a finished document. The certificate is the service's own, so it
/// shows that the file is as the service left it, and not who signed. The names were read from real files.
/// </summary>
internal static class PlatformSeals
{
    internal const string DocuSign = "DocuSign";
    internal const string AcrobatSign = "Acrobat Sign";

    /// <summary>
    /// The certificate names DocuSign itself. Only worth anything once its issuer is recognised: anyone can
    /// make a certificate with this name.
    /// </summary>
    internal static bool NamesDocuSign(X509Certificate2 certificate) =>
        Value(certificate, CommonName) == "DocuSign, Inc." && Value(certificate, Organization) == "DocuSign, Inc.";

    /// <inheritdoc cref="NamesDocuSign"/>
    internal static bool NamesAcrobatSign(X509Certificate2 certificate) =>
        Value(certificate, CommonName) is "Adobe Acrobat Sign" or "Adobe Sign, a Document Cloud solution";

    /// <summary>
    /// Adobe's own root, which no computer recognises by itself. It is here to recognise Acrobat Sign and is
    /// used for nothing else. SHA-256 458E0E21 9698B18D 2D4093D6 336A1254 7953A54C 05DD967C 3A5A268B 772D1B22.
    /// </summary>
    internal static X509Certificate2 LoadAdobeRoot() => X509Certificate2.CreateFromPem(AdobeRootCaG2);

    private const string CommonName = "2.5.4.3";
    private const string Organization = "2.5.4.10";

    private static string? Value(X509Certificate2 certificate, string attribute)
    {
        var values = certificate.SubjectName.EnumerateRelativeDistinguishedNames()
            .Where(n => !n.HasMultipleElements && n.GetSingleElementType().Value == attribute)
            .Select(n => n.GetSingleElementValue())
            .ToList();
        return values is [var only] ? only : null;
    }

    private const string AdobeRootCaG2 = """
        -----BEGIN CERTIFICATE-----
        MIIFpDCCA4ygAwIBAgIQXfEvX1enw+GwAtiTJwzd4TANBgkqhkiG9w0BAQsFADBs
        MQswCQYDVQQGEwJVUzEjMCEGA1UEChMaQWRvYmUgU3lzdGVtcyBJbmNvcnBvcmF0
        ZWQxHTAbBgNVBAsTFEFkb2JlIFRydXN0IFNlcnZpY2VzMRkwFwYDVQQDExBBZG9i
        ZSBSb290IENBIEcyMB4XDTE2MTEyOTAwMDAwMFoXDTQ2MTEyODIzNTk1OVowbDEL
        MAkGA1UEBhMCVVMxIzAhBgNVBAoTGkFkb2JlIFN5c3RlbXMgSW5jb3Jwb3JhdGVk
        MR0wGwYDVQQLExRBZG9iZSBUcnVzdCBTZXJ2aWNlczEZMBcGA1UEAxMQQWRvYmUg
        Um9vdCBDQSBHMjCCAiIwDQYJKoZIhvcNAQEBBQADggIPADCCAgoCggIBALbacmKb
        7oN7MqJG44ojMpdXrC1zdFHLBv97MuaXDKzI59kgZ0hK900lgU8iXW9p2iwYQs/F
        bJ0+cTRxUlKhthpbnRTNu42R5LGI+XAPbQznxqfr82ScT11BwF/mF4hATOsDy5Xv
        sqXmjji9HCN5V8MicQTJcQ6zK9W9U52m7lLt3vK1T/eQKFL9UBd+JN032AoSGxOL
        oxQ55qlJp8bVTBbBX220ZwrnGpl2Q59F7Mwc9KQSUG/6kJ/maqi7l5E//eUgj+CP
        +WO82cW5XQmMp5aSZ6hg1dW2dBLDddEZe7/zl43eWp+S8DRByzQofDt+yAKkp7MJ
        K5Vdhh4RnMGdAkkg1s7e2osxG090hIfqwV4pE5m7QT4ikNJmxxorvZNETfO+FxCJ
        o72i7yMymZWHmKXObvluPvByzqVpuFPldywKvZgHIte730TZ2JZtnArX638/APjD
        KH3hJRJNnx8KH2/WWNTek2IY8vuyMMrFukKMzDiglqfL2QGzyWpObMTazhvP/Z2M
        MjtWVtMoZeGceUTfSq64HNwzFkZoz3rOPYu1ZYw493PEjqaY5fxIMtBd/kv2m5WS
        FUUwBA2eJWKkx0u/cZ91ZAfxSwuGbaplDvr9NzIJXRdtiZRAI4fptFOVzSNvCQ9C
        zK7QQRrbbLdFjsMP3VxSfsIJcrcMATSDLm6BAgMBAAGjQjBAMA4GA1UdDwEB/wQE
        AwIBBjAPBgNVHRMBAf8EBTADAQH/MB0GA1UdDgQWBBSmHOFtVCRMqI9Icr9uqYzV
        5Owx1DANBgkqhkiG9w0BAQsFAAOCAgEAlfp1Y79qJhM2l0QgpaXieeEB7wgURNlA
        QRPQOjw24NlmnM4Kquzx9LSVoP1EPlTx+3ku0dGcTYhZiBsLTeOTjMT4j36j5jKT
        WfWuuGwQboawtSftbmW7Bsy5x8ZEU7g70toZR2HVlXbaR46ChinHlNu79IXBtWZs
        bdG+/btjGrVg6cQAs3U/GAFsoL4G1MkqV6shDvHQNjlzEBbkS0Idcvt+J3sqn/Om
        JU8tAqzNx7e2RLUI2ZH4DT1QjVadgik5UVM9AAeTS1gTsIp3nCCid2aF0MpeIZp1
        u25E8yQRxBYeVFoj1ZYtxwYfcz3X6A68gIb6ZBeRzPq+wt8bEpS8h47O6hJ5pyNB
        bdqBDe6SVdwz7ZUtjGBEJM5oc68j+QNShnke23/duIeK0jopwpyCeEtFckyNjAoL
        YsrGG3+MQQGVDqgYZ/W8Ow0AQz/Zt0RfcqQmfCdbxWbTusR8lpZf8reaPU2X5adp
        YDpY8W+rVNULcsk/Sj+BZ8YpcrMk90BbXf2K7bbzQw2ODtzHphL6SQkt3Ja6oKLa
        WRvQTsaK7K8w+WSilfCtt4u4AAxByxlwmt/KHeMfHZskty/rHLyk7kwgtRzXdvpA
        7quYkGyLWtTtZoB5J1b7OYUraMDuqG1s39jMchHjda1GqOwsBWxDqC4HqtdY7TK2
        ofZLvqTHvT4=
        -----END CERTIFICATE-----
        """;
}
