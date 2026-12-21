// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using NSail.Backup;

namespace NSail.BaseServices.WebApi;

// Stands in while the named certificate is not on disk, so a key minted before UseBaseWebApi
// refuses the host — by a seed, say — is refused instead of written in clear.
sealed class MissingCertificateEncryptor(string path) : IXmlEncryptor
{
    public EncryptedXmlInfo Encrypt(XElement plaintextElement)
    {
        throw new InvalidOperationException(KeyRing.NoCertificateAt(path));
    }
}
