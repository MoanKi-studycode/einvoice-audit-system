using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;

namespace EInvoiceAudit.UnitTests.TestHelpers;

internal static class SampleDataLocator
{
    public static string? TryFindFile(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "sample-data", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    public static byte[]? TryReadBytes(string fileName)
    {
        var path = TryFindFile(fileName);
        return path is null ? null : File.ReadAllBytes(path);
    }
}

internal enum SigningTimePlacement
{
    SignedObject,
    UnsignedObject,
    Absent
}

internal sealed record GeneratedSignedInvoice(
    byte[] XmlBytes,
    X509Certificate2 RootCa,
    X509Certificate2 SignerCert);

internal static class SignedInvoiceXmlFactory
{
    public static GeneratedSignedInvoice CreateSignedCashRegisterInvoice(
        string sellerTaxCode = "056169000243",
        string sellerName = "HỘ KINH DOANH LẠI THỊ NGỌC LAN",
        string certTaxCode = "4201400541",
        string certCommonName = "LẠI THỊ NGỌC LAN",
        string templateCode = "2",
        string serialCode = "C26MYY",
        string invoiceNumber = "00000913",
        string issueDate = "2026-11-25",
        string signingTimeLocal = "2026-11-25T14:46:03",
        decimal totalAmount = 300000m,
        bool wrapInTDiep = false,
        string? mccqt = "M2-26-76AH1-00003000992",
        bool includeDlhdonReference = true,
        bool useEmptyEnvelopedReference = false,
        bool includeCqtSignature = false,
        SigningTimePlacement signingTimePlacement = SigningTimePlacement.SignedObject,
        string? conflictingSignedSigningTimeLocal = null)
    {
        var notBefore = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var notAfter = new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero);

        using var rootKey = RSA.Create(2048);
        var rootReq = new CertificateRequest("CN=Test VN Root CA, O=Test CA, C=VN", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        var rootCertWithKey = rootReq.CreateSelfSigned(notBefore, notAfter);

        using var leafKey = RSA.Create(2048);
        var subject = $"CN={certCommonName}, OID.0.9.2342.19200300.100.1.1=MST:{certTaxCode}, C=VN";
        var leafReq = new CertificateRequest(subject, leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        leafReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        var leafSerial = new byte[12];
        RandomNumberGenerator.Fill(leafSerial);
        var leafCertPublic = leafReq.Create(rootCertWithKey, notBefore, notAfter, leafSerial);
        var leafCertWithKey = leafCertPublic.CopyWithPrivateKey(leafKey);

        var amountStr = totalAmount.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture);
        var mccqtXml = mccqt is null ? string.Empty : $"<MCCQT>{mccqt}</MCCQT>";
        var cqtContainerXml = includeCqtSignature ? "<CQT></CQT>" : string.Empty;
        var hdonXml =
            $"<HDon>" +
            $"<DLHDon Id=\"TESTTXN12345\">" +
            $"<TTChung>" +
            $"<PBan>2.1.0</PBan>" +
            $"<THDon>Hóa đơn bán hàng khởi tạo từ máy tính tiền</THDon>" +
            $"<KHMSHDon>{templateCode}</KHMSHDon>" +
            $"<KHHDon>{serialCode}</KHHDon>" +
            $"<SHDon>{invoiceNumber}</SHDon>" +
            $"<NLap>{issueDate}</NLap>" +
            $"<DVTTe>VND</DVTTe>" +
            $"<TGia>1.00</TGia>" +
            $"</TTChung>" +
            $"<NDHDon>" +
            $"<NBan><Ten>{sellerName}</Ten><MST>{sellerTaxCode}</MST><DChi>Nha Trang</DChi></NBan>" +
            $"<NMua><Ten>Trường Đại Học Nha Trang</Ten><MST>4200433424</MST></NMua>" +
            $"<DSHHDVu><HHDVu><TChat>1</TChat><STT>1</STT><THHDVu>Hoa tươi</THHDVu><DVTinh>Bó</DVTinh><SLuong>1.000000</SLuong><DGia>{amountStr}</DGia><STCKhau>0.000000</STCKhau><ThTien>{amountStr}</ThTien></HHDVu></DSHHDVu>" +
            $"<TToan><TTCKTMai>0.000000</TTCKTMai><TgTTTBSo>{amountStr}</TgTTTBSo></TToan>" +
            $"</NDHDon>" +
            $"</DLHDon>" +
            $"{mccqtXml}" +
            $"<DSCKS><NBan></NBan>{cqtContainerXml}</DSCKS>" +
            $"</HDon>";

        var fullXml = wrapInTDiep
            ? $"<?xml version=\"1.0\" encoding=\"utf-8\"?><TDiep><TTChung><PBan>2.1.0</PBan></TTChung><DLieu>{hdonXml}</DLieu></TDiep>"
            : $"<?xml version=\"1.0\" encoding=\"utf-8\"?>{hdonXml}";

        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.LoadXml(fullXml);

        var signedXml = new SignedXml(doc)
        {
            SigningKey = leafCertWithKey.GetRSAPrivateKey()
        };
        signedXml.Signature.Id = "seller";
        signedXml.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigC14NTransformUrl;
        signedXml.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;

        if (useEmptyEnvelopedReference)
        {
            var envelopedRef = new Reference(string.Empty) { DigestMethod = SignedXml.XmlDsigSHA256Url };
            envelopedRef.AddTransform(new XmlDsigEnvelopedSignatureTransform());
            envelopedRef.AddTransform(new XmlDsigExcC14NTransform());
            signedXml.AddReference(envelopedRef);
        }
        else if (includeDlhdonReference)
        {
            var dataRef = new Reference("#TESTTXN12345") { DigestMethod = SignedXml.XmlDsigSHA256Url };
            dataRef.AddTransform(new XmlDsigExcC14NTransform());
            dataRef.AddTransform(new XmlDsigEnvelopedSignatureTransform());
            signedXml.AddReference(dataRef);
        }

        if (signingTimePlacement != SigningTimePlacement.Absent)
        {
            signedXml.AddObject(BuildSigningTimeObject("SigningTime", signingTimeLocal));
            if (signingTimePlacement == SigningTimePlacement.SignedObject)
            {
                signedXml.AddReference(new Reference("#SigningTime") { DigestMethod = SignedXml.XmlDsigSHA256Url });
            }
        }

        if (conflictingSignedSigningTimeLocal is not null)
        {
            signedXml.AddObject(BuildSigningTimeObject("SigningTimeConflict", conflictingSignedSigningTimeLocal));
            signedXml.AddReference(new Reference("#SigningTimeConflict") { DigestMethod = SignedXml.XmlDsigSHA256Url });
        }

        var keyInfo = new KeyInfo();
        keyInfo.AddClause(new KeyInfoX509Data(leafCertPublic));
        signedXml.KeyInfo = keyInfo;

        signedXml.ComputeSignature();
        var signatureEl = signedXml.GetXml();

        var nbanNode = doc.GetElementsByTagName("DSCKS")[0]!.SelectSingleNode("NBan")!;
        nbanNode.AppendChild(doc.ImportNode(signatureEl, true));

        if (includeCqtSignature)
        {
            using var cqtKey = RSA.Create(2048);
            var cqtReq = new CertificateRequest("CN=Tổng cục Thuế, O=Bộ Tài chính, C=VN", cqtKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            cqtReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
            cqtReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            var cqtSerial = new byte[12];
            RandomNumberGenerator.Fill(cqtSerial);
            using var cqtCertPublic = cqtReq.Create(rootCertWithKey, notBefore, notAfter, cqtSerial);
            using var cqtCertWithKey = cqtCertPublic.CopyWithPrivateKey(cqtKey);

            var cqtSignedXml = new SignedXml(doc)
            {
                SigningKey = cqtCertWithKey.GetRSAPrivateKey()
            };
            cqtSignedXml.Signature.Id = "cqt";
            cqtSignedXml.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigC14NTransformUrl;
            cqtSignedXml.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;

            var cqtDataRef = new Reference("#TESTTXN12345") { DigestMethod = SignedXml.XmlDsigSHA256Url };
            cqtDataRef.AddTransform(new XmlDsigExcC14NTransform());
            cqtDataRef.AddTransform(new XmlDsigEnvelopedSignatureTransform());
            cqtSignedXml.AddReference(cqtDataRef);

            var cqtKeyInfo = new KeyInfo();
            cqtKeyInfo.AddClause(new KeyInfoX509Data(cqtCertPublic));
            cqtSignedXml.KeyInfo = cqtKeyInfo;

            cqtSignedXml.ComputeSignature();
            var cqtSigEl = cqtSignedXml.GetXml();
            var cqtNode = doc.GetElementsByTagName("DSCKS")[0]!.SelectSingleNode("CQT")!;
            cqtNode.AppendChild(doc.ImportNode(cqtSigEl, true));
        }

        var bytes = Encoding.UTF8.GetBytes(doc.OuterXml);
        var rootPublic = new X509Certificate2(rootCertWithKey.Export(X509ContentType.Cert));
        var leafPublicOnly = new X509Certificate2(leafCertPublic.Export(X509ContentType.Cert));

        rootCertWithKey.Dispose();
        leafCertWithKey.Dispose();
        leafCertPublic.Dispose();

        return new GeneratedSignedInvoice(bytes, rootPublic, leafPublicOnly);
    }

    public static byte[] InjectUnsignedSigningTimeObject(byte[] signedXmlBytes, string forgedSigningTimeLocal, string objectId)
    {
        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.LoadXml(Encoding.UTF8.GetString(signedXmlBytes));

        var namespaces = new XmlNamespaceManager(doc.NameTable);
        namespaces.AddNamespace("ds", SignedXml.XmlDsigNamespaceUrl);
        var sellerSignature = (XmlElement)doc.SelectSingleNode("//DSCKS/NBan/ds:Signature", namespaces)!;
        var firstObject = sellerSignature.SelectSingleNode("ds:Object", namespaces);

        var forgedObject = doc.CreateElement("Object", SignedXml.XmlDsigNamespaceUrl);
        forgedObject.SetAttribute("Id", objectId);
        var forgedProperties = doc.CreateElement("SignatureProperties", string.Empty);
        var forgedProperty = doc.CreateElement("SignatureProperty", string.Empty);
        forgedProperty.SetAttribute("Target", "#seller");
        var forgedSigningTime = doc.CreateElement("SigningTime", string.Empty);
        forgedSigningTime.InnerText = forgedSigningTimeLocal;
        forgedProperty.AppendChild(forgedSigningTime);
        forgedProperties.AppendChild(forgedProperty);
        forgedObject.AppendChild(forgedProperties);

        if (firstObject is null)
        {
            sellerSignature.AppendChild(forgedObject);
        }
        else
        {
            sellerSignature.InsertBefore(forgedObject, firstObject);
        }

        return Encoding.UTF8.GetBytes(doc.OuterXml);
    }

    private static DataObject BuildSigningTimeObject(string objectId, string signingTimeLocal)
    {
        var propsDoc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        propsDoc.LoadXml($"<SignatureProperties xmlns=\"\"><SignatureProperty Target=\"#seller\"><SigningTime>{signingTimeLocal}</SigningTime></SignatureProperty></SignatureProperties>");
        return new DataObject
        {
            Id = objectId,
            Data = propsDoc.ChildNodes
        };
    }

    public static byte[] CreateBlankScannedPdf()
    {
        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        var offsets = new List<int>();

        void AddObject(int id, string body)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{id} 0 obj\n{body}\nendobj\n");
        }

        AddObject(1, "<< /Type /Catalog /Pages 2 0 R >>");
        AddObject(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        AddObject(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>");
        AddObject(4, "<< /Length 0 >>\nstream\n\nendstream");

        var xrefOffset = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {offsets.Count + 1}\n");
        sb.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            sb.Append($"{offset:D10} 00000 n \n");
        }

        sb.Append($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
