using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;

namespace EInvoiceAudit.TestFixtures;

public enum SigningTimePlacement
{
    SignedObject,
    UnsignedObject,
    Absent
}

public sealed record GeneratedSignedInvoice(
    byte[] XmlBytes,
    X509Certificate2 RootCa,
    X509Certificate2 SignerCert);

public static class SignedInvoiceXmlFactory
{
    public const string DefaultDlhdonId = "TESTTXN12345";
    public const string TaxAuthoritySubject = "CN=Tổng cục Thuế, O=Bộ Tài chính, C=VN";

    public static GeneratedSignedInvoice CreateSignedCashRegisterInvoice(
        string sellerTaxCode = "099000000243",
        string sellerName = "HỘ KINH DOANH MẪU THỊ GIẢ LẬP",
        string certTaxCode = "9900000101",
        string certCommonName = "MẪU THỊ GIẢ LẬP",
        string templateCode = "2",
        string serialCode = "C26MGL",
        string invoiceNumber = "00090913",
        string issueDate = "2026-11-25",
        string signingTimeLocal = "2026-11-25T14:30:00",
        decimal totalAmount = 300000m,
        bool wrapInTDiep = false,
        string? mccqt = "M2-26-99ZZ9-00009000992",
        bool includeDlhdonReference = true,
        bool useEmptyEnvelopedReference = false,
        bool includeCqtSignature = false,
        SigningTimePlacement signingTimePlacement = SigningTimePlacement.SignedObject,
        string? conflictingSignedSigningTimeLocal = null,
        X509Certificate2? issuer = null,
        string dlhdonId = DefaultDlhdonId,
        string buyerTaxCode = "9900000202",
        string buyerName = "Trường Đại Học Thử Nghiệm",
        X509Certificate2? cqtIssuer = null,
        string cqtSubject = TaxAuthoritySubject,
        string? hdonId = null,
        bool referenceHdonInsteadOfDlhdon = false,
        string? xpathFilterTransform = null,
        string? relatedInvoiceXml = null,
        string? paymentMethod = null)
    {
        var ownsIssuer = issuer is null;
        var rootCertWithKey = issuer ?? TestPki.CreateRoot("CN=Test VN Root CA, O=Test CA, C=VN");
        try
        {
            var subject = $"CN={certCommonName}, OID.0.9.2342.19200300.100.1.1=MST:{certTaxCode}, C=VN";
            using var leafCertWithKey = TestPki.IssueLeaf(rootCertWithKey, subject, TestPki.ValidFrom, TestPki.ValidTo);
            using var leafCertPublic = TestPki.PublicOnly(leafCertWithKey);

            var amountStr = totalAmount.ToString("0.000000", CultureInfo.InvariantCulture);
            var mccqtXml = mccqt is null ? string.Empty : $"<MCCQT>{mccqt}</MCCQT>";
            var cqtContainerXml = includeCqtSignature ? "<CQT></CQT>" : string.Empty;
            var hdonXml =
                (hdonId is null ? "<HDon>" : $"<HDon Id=\"{hdonId}\">") +
                $"<DLHDon Id=\"{dlhdonId}\">" +
                $"<TTChung>" +
                $"<PBan>2.1.0</PBan>" +
                $"<THDon>Hóa đơn bán hàng khởi tạo từ máy tính tiền</THDon>" +
                $"<KHMSHDon>{templateCode}</KHMSHDon>" +
                $"<KHHDon>{serialCode}</KHHDon>" +
                $"<SHDon>{invoiceNumber}</SHDon>" +
                $"<NLap>{issueDate}</NLap>" +
                $"<DVTTe>VND</DVTTe>" +
                $"<TGia>1.00</TGia>" +
                (paymentMethod is null ? string.Empty : $"<HTTToan>{paymentMethod}</HTTToan>") +
                $"{relatedInvoiceXml}" +
                $"</TTChung>" +
                $"<NDHDon>" +
                $"<NBan><Ten>{sellerName}</Ten><MST>{sellerTaxCode}</MST><DChi>Địa chỉ thử nghiệm</DChi></NBan>" +
                $"<NMua><Ten>{buyerName}</Ten><MST>{buyerTaxCode}</MST></NMua>" +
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

            var signedXml = new VendorSignedXml(doc)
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
                var targetId = referenceHdonInsteadOfDlhdon
                    ? hdonId ?? throw new ArgumentException("hdonId is required to reference <HDon>.", nameof(hdonId))
                    : dlhdonId;
                var dataRef = new Reference($"#{targetId}") { DigestMethod = SignedXml.XmlDsigSHA256Url };
                if (xpathFilterTransform is not null)
                {
                    dataRef.AddTransform(CreateXPathTransform(xpathFilterTransform));
                }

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
                using var cqtCertWithKey = TestPki.IssueLeaf(cqtIssuer ?? rootCertWithKey, cqtSubject, TestPki.ValidFrom, TestPki.ValidTo);
                AppendCqtSignature(doc, cqtCertWithKey, Array.Empty<X509Certificate2>(), dlhdonId);
            }

            var bytes = Encoding.UTF8.GetBytes(doc.OuterXml);
            return new GeneratedSignedInvoice(bytes, TestPki.PublicOnly(rootCertWithKey), TestPki.PublicOnly(leafCertPublic));
        }
        finally
        {
            if (ownsIssuer)
            {
                rootCertWithKey.Dispose();
            }
        }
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

    public static byte[] AddTaxAuthoritySignature(
        byte[] signedXmlBytes,
        X509Certificate2 cqtSignerWithKey,
        IReadOnlyCollection<X509Certificate2>? embeddedChain = null,
        string? mccqt = null,
        string dlhdonId = DefaultDlhdonId)
    {
        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.LoadXml(Encoding.UTF8.GetString(signedXmlBytes));

        var dscks = (XmlElement)doc.GetElementsByTagName("DSCKS")[0]!;
        if (mccqt is not null)
        {
            var existing = dscks.ParentNode!.SelectSingleNode("MCCQT");
            if (existing is null)
            {
                var mccqtElement = doc.CreateElement("MCCQT");
                mccqtElement.InnerText = mccqt;
                dscks.ParentNode!.InsertBefore(mccqtElement, dscks);
            }
            else
            {
                existing.InnerText = mccqt;
            }
        }

        if (dscks.SelectSingleNode("CQT") is null)
        {
            dscks.AppendChild(doc.CreateElement("CQT"));
        }

        AppendCqtSignature(doc, cqtSignerWithKey, embeddedChain ?? Array.Empty<X509Certificate2>(), dlhdonId);
        return Encoding.UTF8.GetBytes(doc.OuterXml);
    }

    private static void AppendCqtSignature(
        XmlDocument doc,
        X509Certificate2 cqtCertWithKey,
        IReadOnlyCollection<X509Certificate2> embeddedChain,
        string dlhdonId)
    {
        using var cqtCertPublic = TestPki.PublicOnly(cqtCertWithKey);

        var cqtSignedXml = new VendorSignedXml(doc)
        {
            SigningKey = cqtCertWithKey.GetRSAPrivateKey()
        };
        cqtSignedXml.Signature.Id = "cqt";
        cqtSignedXml.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigC14NTransformUrl;
        cqtSignedXml.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;

        var cqtDataRef = new Reference($"#{dlhdonId}") { DigestMethod = SignedXml.XmlDsigSHA256Url };
        cqtDataRef.AddTransform(new XmlDsigExcC14NTransform());
        cqtDataRef.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        cqtSignedXml.AddReference(cqtDataRef);

        var cqtKeyInfo = new KeyInfo();
        var x509Data = new KeyInfoX509Data(cqtCertPublic);
        foreach (var certificate in embeddedChain)
        {
            x509Data.AddCertificate(TestPki.PublicOnly(certificate));
        }

        cqtKeyInfo.AddClause(x509Data);
        cqtSignedXml.KeyInfo = cqtKeyInfo;

        cqtSignedXml.ComputeSignature();
        var cqtNode = doc.GetElementsByTagName("DSCKS")[0]!.SelectSingleNode("CQT")!;
        cqtNode.AppendChild(doc.ImportNode(cqtSignedXml.GetXml(), true));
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
    private static XmlDsigXPathTransform CreateXPathTransform(string expression)
    {
        var holder = new XmlDocument { XmlResolver = null };
        var xpath = holder.CreateElement("XPath", SignedXml.XmlDsigNamespaceUrl);
        xpath.InnerText = expression;
        holder.AppendChild(xpath);

        var transform = new XmlDsigXPathTransform();
        transform.LoadInnerXml(holder.ChildNodes);
        return transform;
    }

    private sealed class VendorSignedXml : SignedXml
    {
        public VendorSignedXml(XmlDocument document)
            : base(document)
        {
        }

        public override XmlElement? GetIdElement(XmlDocument? document, string idValue)
        {
            var matches = document?.SelectNodes("//*[@Id or @ID or @id]")?
                .OfType<XmlElement>()
                .Where(e => e.GetAttribute("Id") == idValue || e.GetAttribute("ID") == idValue || e.GetAttribute("id") == idValue)
                .ToList();
            return matches is { Count: 1 } ? matches[0] : null;
        }
    }
}
