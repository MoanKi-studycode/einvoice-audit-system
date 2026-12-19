import type {
  AuditCheckDto,
  ReconciliationMismatchItemDto,
  RejectedFileItemDto,
} from '../types';
import { formatCurrency, formatDate, formatDateTimeVn, formatNumber } from './format';

export type AuditDetailsMap = Record<string, string>;

export interface FormattedDetailEntry {
  key: string;
  label: string;
  value: string;
  isCode?: boolean;
}

export interface TranslatedRejectedFile {
  codeLabel: string;
  message: string;
}

const PDF_FIELD_LABELS: Record<string, string> = {
  total_amount: 'Tổng tiền thanh toán',
  invoice_number: 'Số hóa đơn',
  seller_tax_code: 'MST người bán',
  serial_code: 'Ký hiệu hóa đơn',
  buyer_tax_code: 'MST người mua',
  buyer_name: 'Tên người mua',
  line_items: 'Số lượng, đơn giá, thành tiền từng dòng hàng',
};

const PDF_TEXT_ONLY_NOTE =
  'Hệ thống chỉ so sánh phần chữ trong tệp PDF, không phát hiện được hình ảnh hoặc chữ vẽ đè lên trên. Khi cần dùng số liệu, hãy căn cứ vào tệp XML gốc.';

const EXTERNAL_FAILURE_LABELS: Record<string, string> = {
  TIMEOUT: 'hết thời gian chờ kết nối',
  NETWORK_ERROR: 'lỗi kết nối mạng',
  HTTP_429: 'vượt giới hạn lượt tra cứu (HTTP 429)',
  HTTP_500: 'máy chủ VietQR gặp sự cố (HTTP 500)',
  HTTP_502: 'lỗi cổng kết nối VietQR (HTTP 502)',
  HTTP_503: 'dịch vụ VietQR tạm gián đoạn (HTTP 503)',
  HTTP_504: 'máy chủ VietQR phản hồi quá hạn (HTTP 504)',
  INVALID_JSON: 'dữ liệu phản hồi không hợp lệ',
};

const CQT_TRUST_REASON_LABELS: Record<string, string> = {
  NO_CQT_TRUST_ANCHORS: 'Kho tin cậy CQT (CQT_CA_CERTS_PATH) chưa có Root CA nào',
  ISSUER_NOT_IN_CQT_STORE: 'Đơn vị cấp chứng thư CQT chưa nối tới Root CA nào trong kho tin cậy CQT',
  CHAIN_BUILD_ERROR: 'Không dựng được chuỗi chứng thư CQT',
};

const CQT_TRUST_VALUE_LABELS: Record<string, string> = {
  CQT_CERT_TRUSTED: 'Tin cậy (thuộc kho CQT)',
  CQT_CERT_SELF_SIGNED: 'Chứng thư tự ký — không tin cậy',
  CQT_CERT_UNTRUSTED: 'Không tin cậy',
  CQT_ISSUER_MISMATCH: 'Mạo danh đơn vị cấp',
  CQT_CERT_REVOKED: 'Đã bị thu hồi',
  CQT_IDENTITY_MISMATCH: 'Không phải chứng thư của Cơ quan Thuế',
  CQT_TRUST_ANCHOR_MISSING: 'Chưa xác minh được (thiếu Root CA của CQT)',
};

const DETAIL_KEY_LABELS: Record<string, string> = {
  errorCode: 'Mã kỹ thuật',
  sellerSignature: 'Chữ ký người bán',
  cqtSignature: 'Chữ ký CQT',
  isCashRegister: 'HĐ máy tính tiền',
  mccqtPresent: 'Có mã CQT',
  signerSubject: 'Chủ thể chữ ký',
  identityCode: 'Khớp định danh người ký',
  certificateTaxCode: 'MST trên chứng thư',
  certificateCommonName: 'Tên trên chứng thư (CN)',
  note: 'Ghi chú',
  error: 'Chi tiết kỹ thuật',
  signingTimeUtc: 'Thời điểm ký (UTC)',
  signingTimeLocal: 'Thời điểm ký (VN)',
  signingTimeCoverage: 'Phạm vi chữ ký bao phủ thời điểm ký',
  unsignedSigningTime: 'Thời điểm ký nằm ngoài vùng ký (bị bỏ qua)',
  ignoredUnsignedSigningTimeCount: 'Số thẻ thời điểm ký ngoài vùng ký',
  issueDate: 'Ngày lập hóa đơn',
  certNotBeforeUtc: 'Hiệu lực chứng thư từ',
  certNotAfterUtc: 'Hiệu lực chứng thư đến',
  delayDays: 'Số ngày ký chậm',
  chain: 'Chuỗi chứng thư CA',
  verificationTimeUtc: 'Thời điểm xác thực',
  revocationMode: 'Chế độ kiểm tra thu hồi',
  revocationCheck: 'Kiểm tra thu hồi OCSP/CRL',
  revocationSource: 'Nguồn xác minh thu hồi',
  revocationDateUtc: 'Thời điểm thu hồi chứng thư',
  revocationReason: 'Lý do thu hồi',
  revocationEvidence: 'Kết quả tra cứu thu hồi theo từng chứng thư',
  crlSha256: 'SHA-256 của CRL đã dùng',
  chainStatus: 'Trạng thái chuỗi CA',
  reason: 'Nguyên nhân',
  issuer: 'Đơn vị cấp chứng thư',
  computedTotal: 'Tổng tiền tính toán',
  declaredTotal: 'Tổng tiền trên hóa đơn',
  sumLineTotals: 'Tổng thành tiền các dòng',
  totalDiscount: 'Tổng chiết khấu',
  totalVat: 'Tổng tiền thuế GTGT',
  roundingTolerance: 'Sai số làm tròn cho phép',
  violations: 'Chi tiết sai lệch',
  vatRateSummary: 'Đối chiếu bảng tổng hợp theo thuế suất',
  currencyCode: 'Loại tiền (DVTTe)',
  exchangeRate: 'Tỷ giá (TGia)',
  totalAmountVnd: 'Tổng tiền quy đổi VND',
  warnings: 'Cảnh báo',
  taxCode: 'MST tra cứu',
  sellerName: 'Tên người bán trên HĐ',
  registeredName: 'Tên đăng ký (VietQR)',
  registeredAddress: 'Địa chỉ đăng ký',
  fromCache: 'Từ bộ nhớ đệm',
  pdfSellerTaxCode: 'MST người bán (PDF)',
  xmlSellerTaxCode: 'MST người bán (XML)',
  pdfSerialCode: 'Ký hiệu (PDF)',
  xmlSerialCode: 'Ký hiệu (XML)',
  pdfInvoiceNumber: 'Số hóa đơn (PDF)',
  xmlInvoiceNumber: 'Số hóa đơn (XML)',
  pdfTotalAmount: 'Tổng tiền (PDF)',
  pdfMccqt: 'Mã CQT (PDF)',
  xmlMccqt: 'Mã CQT (XML)',
  pdfBuyerTaxCode: 'MST người mua (PDF)',
  xmlBuyerTaxCode: 'MST người mua (XML)',
  comparedFields: 'Trường đã đối chiếu',
  xmlTotalAmount: 'Tổng tiền (XML)',
  mismatches: 'Nội dung sai lệch',
  missingFields: 'Trường chưa đọc được',
  status: 'Trạng thái',
  certThumbprint: 'Mã nhận dạng chứng thư',
  certSerialNumber: 'Số sê-ri chứng thư',
  certSubject: 'Chủ thể chứng thư',
  certCommonName: 'Tên chứng thư (CN)',
  claimedIssuer: 'CA được ghi là đơn vị cấp',
  trustedCaThumbprint: 'Mã nhận dạng CA thật trong kho tin cậy',
  untrustedRoot: 'Chứng thư gốc không được tin cậy',
  cqtCertificateTrust: 'Độ tin cậy chứng thư CQT',
  cqtCertificateSubject: 'Chủ thể chứng thư CQT',
  cqtCertificateIssuer: 'Đơn vị cấp chứng thư CQT',
  cqtCertificateThumbprint: 'Mã nhận dạng chứng thư CQT',
  cqtTrustStore: 'Kho tin cậy CQT',
  cqtChain: 'Chuỗi chứng thư CQT',
  cqtChainStatus: 'Trạng thái chuỗi CQT',
  cqtVerificationTimeUtc: 'Thời điểm xác thực chuỗi CQT',
  cqtRevocationCheck: 'Kiểm tra thu hồi chứng thư CQT',
  expectedSignerNames: 'Tên đơn vị CQT hợp lệ',
};

const CURRENCY_DETAIL_KEYS = new Set([
  'computedTotal',
  'declaredTotal',
  'sumLineTotals',
  'totalDiscount',
  'totalVat',
  'roundingTolerance',
  'pdfTotalAmount',
  'xmlTotalAmount',
]);

const DATETIME_DETAIL_KEYS = new Set([
  'signingTimeUtc',
  'certNotBeforeUtc',
  'certNotAfterUtc',
  'verificationTimeUtc',
  'cqtVerificationTimeUtc',
  'revocationDateUtc',
]);

const CODE_VALUE_KEYS = new Set([
  'crlSha256',
  'errorCode',
  'certThumbprint',
  'trustedCaThumbprint',
  'cqtCertificateThumbprint',
  'cqtCertificateTrust',
  'certSerialNumber',
  'taxCode',
  'certificateTaxCode',
  'pdfSellerTaxCode',
  'xmlSellerTaxCode',
  'pdfBuyerTaxCode',
  'xmlBuyerTaxCode',
  'pdfSerialCode',
  'xmlSerialCode',
  'pdfInvoiceNumber',
  'xmlInvoiceNumber',
]);

export function parseAuditDetails(detailsJson: string | null): AuditDetailsMap | null {
  if (!detailsJson) {
    return null;
  }
  try {
    const parsed = JSON.parse(detailsJson) as Record<string, unknown>;
    const entries: AuditDetailsMap = {};
    for (const [k, v] of Object.entries(parsed)) {
      if (v !== null && v !== undefined && String(v).trim() !== '') {
        entries[k] = String(v);
      }
    }
    return Object.keys(entries).length > 0 ? entries : null;
  } catch {
    return null;
  }
}

function parseNumericString(raw: string | undefined): number | null {
  if (!raw) {
    return null;
  }
  const normalized = raw.trim().replace(/,/g, '');
  const num = Number(normalized);
  return Number.isFinite(num) ? num : null;
}

function formatAmountFromRaw(raw: string | undefined, currencyCode = 'VND'): string {
  const num = parseNumericString(raw);
  return num !== null ? formatCurrency(num, currencyCode) : (raw ?? '—');
}

function translateExternalReason(reason: string | undefined): string {
  if (!reason) {
    return 'dịch vụ ngoài không phản hồi';
  }
  const key = reason.trim().toUpperCase();
  if (EXTERNAL_FAILURE_LABELS[key]) {
    return EXTERNAL_FAILURE_LABELS[key];
  }
  if (key.startsWith('HTTP_')) {
    return `mã phản hồi ${key.replace('_', ' ')}`;
  }
  return reason;
}

function translatePdfFieldList(raw: string | undefined): string {
  if (!raw) {
    return 'một số trường';
  }
  return raw
    .split(',')
    .map((item) => {
      const trimmed = item.trim();
      return PDF_FIELD_LABELS[trimmed] ?? trimmed;
    })
    .filter((x) => x.length > 0)
    .join(', ');
}

function translateMathViolation(raw: string, currencyCode = 'VND'): string {
  const lineAmount = /^LINE_(\d+)_AMOUNT_MISMATCH:\s*([^\s]+)\s*x\s*([^\s]+)\s*-\s*([^\s]+)\s*=\s*([^\s]+)\s*!=\s*([^\s]+)$/i.exec(raw);
  if (lineAmount) {
    const [, lineNo, qty, unitPrice, discount, expected, declared] = lineAmount;
    const qtyNum = parseNumericString(qty);
    return `Dòng ${lineNo}: Thành tiền sai công thức (${qtyNum !== null ? formatNumber(qtyNum) : qty} × ${formatAmountFromRaw(unitPrice, currencyCode)} − ${formatAmountFromRaw(discount, currencyCode)} = ${formatAmountFromRaw(expected, currencyCode)}, nhưng hóa đơn ghi ${formatAmountFromRaw(declared, currencyCode)}).`;
  }

  const lineVat = /^LINE_(\d+)_VAT_MISMATCH:\s*([^\s]+)\s*x\s*([^\s]+)\s*=\s*([^\s]+)\s*!=\s*([^\s]+)$/i.exec(raw);
  if (lineVat) {
    const [, lineNo, baseAmount, rate, expectedVat, declaredVat] = lineVat;
    return `Dòng ${lineNo}: Tiền thuế GTGT không khớp thuế suất (${formatAmountFromRaw(baseAmount, currencyCode)} × ${rate} = ${formatAmountFromRaw(expectedVat, currencyCode)}, nhưng hóa đơn ghi ${formatAmountFromRaw(declaredVat, currencyCode)}).`;
  }

  const vatTotal = /^VAT_TOTAL_MISMATCH:\s*sum\(line VAT\)\s*([^\s]+)\s*!=\s*TgTThue\s*([^\s]+)$/i.exec(raw);
  if (vatTotal) {
    const [, sumVat, declaredVat] = vatTotal;
    return `Tổng tiền thuế GTGT các dòng (${formatAmountFromRaw(sumVat, currencyCode)}) không khớp tổng tiền thuế trên hóa đơn (${formatAmountFromRaw(declaredVat, currencyCode)}).`;
  }

  const subtotal = /^SUBTOTAL_MISMATCH:\s*sum\(line totals\)\s*([^\s]+)\s*\(discount\s*([^)]+)\)\s*!=\s*TgTCThue\s*([^\s]+)$/i.exec(raw);
  if (subtotal) {
    const [, sumLines, discount, declaredSubtotal] = subtotal;
    return `Tổng thành tiền các dòng (${formatAmountFromRaw(sumLines, currencyCode)}, chiết khấu ${formatAmountFromRaw(discount, currencyCode)}) không khớp tổng tiền chưa thuế (${formatAmountFromRaw(declaredSubtotal, currencyCode)}).`;
  }

  const totalAmount = /^TOTAL_AMOUNT_MISMATCH:\s*([^\s]+)\s*-\s*([^\s]+)\s*\+\s*([^\s]+)\s*=\s*([^\s]+)\s*!=\s*TgTTTBSo\s*([^\s]+)$/i.exec(raw);
  if (totalAmount) {
    const [, goodsSum, discount, vat, computed, declared] = totalAmount;
    return `Tổng tiền thanh toán tính toán (${formatAmountFromRaw(goodsSum, currencyCode)} − ${formatAmountFromRaw(discount, currencyCode)} + ${formatAmountFromRaw(vat, currencyCode)} = ${formatAmountFromRaw(computed, currencyCode)}) không khớp tổng tiền trên hóa đơn (${formatAmountFromRaw(declared, currencyCode)}).`;
  }

  const rateSummary = /^VAT_RATE_SUMMARY_MISMATCH:\s*TSuat\s+(\S+)\s+lines ThTien\s+(\S+)\s*\/\s*TThue\s+(\S+)\s*!=\s*LTSuat ThTien\s+(\S+)\s*\/\s*TThue\s+(\S+)$/i.exec(raw);
  if (rateSummary) {
    const [, rate, lineBase, lineVat, declaredBase, declaredVat] = rateSummary;
    const declaredVatText = declaredVat === '-' ? 'không ghi' : formatAmountFromRaw(declaredVat, currencyCode);
    return `Bảng tổng hợp theo thuế suất ${rate} (<LTSuat>) không khớp chi tiết hàng hóa: các dòng hàng cộng lại ${formatAmountFromRaw(lineBase, currencyCode)} tiền chưa thuế / ${formatAmountFromRaw(lineVat, currencyCode)} tiền thuế, nhưng bảng tổng hợp ghi ${formatAmountFromRaw(declaredBase, currencyCode)} / ${declaredVatText}. Cần kiểm tra lại mức thuế suất khai trên hóa đơn (ví dụ thuế suất giảm 8%).`;
  }

  return raw;
}

function translateMathWarning(raw: string): string {
  const missingRate = /^EXCHANGE_RATE_MISSING:\s*DVTTe\s+(\S+)\s+requires TGia > 0 \(TGia=([^)]*)\)/i.exec(raw);
  if (missingRate) {
    const [, currency, declared] = missingRate;
    const declaredText = declared === 'missing' ? 'không ghi tỷ giá' : `tỷ giá ghi ${declared}`;
    return `Hóa đơn ghi bằng ngoại tệ ${currency} nhưng ${declaredText} (<TGia> phải lớn hơn 0). Hệ thống chưa quy đổi được sang VND nên hóa đơn này tạm thời không được cộng vào tổng tiền Danh sách, Báo cáo và Bảng kê Excel. Vui lòng đề nghị người bán cung cấp lại hóa đơn có tỷ giá.`;
  }
  if (raw.startsWith('TOTAL_AMOUNT_MISSING')) {
    return 'Hóa đơn thiếu thẻ tổng tiền thanh toán (<TgTTTBSo>), cần kiểm tra lại.';
  }
  if (raw.startsWith('BUYER_TAX_CODE_MISSING')) {
    return 'Hóa đơn đầu vào chưa có MST người mua — cần kiểm tra để đảm bảo điều kiện khấu trừ thuế.';
  }
  const buyerMismatch = /^BUYER_TAX_CODE_MISMATCH:\s*buyer\s+([^\s]+)\s+is not the company tax code\s+(.+)$/i.exec(raw);
  if (buyerMismatch) {
    const [, buyerMst, companyMst] = buyerMismatch;
    return `MST người mua trên hóa đơn đầu vào (${buyerMst}) không khớp với MST doanh nghiệp (${companyMst.trim()}).`;
  }
  if (raw.startsWith('SELLER_TAX_CODE_MISSING')) {
    return 'Hóa đơn đầu ra bị thiếu MST người bán.';
  }
  const sellerMismatch = /^SELLER_TAX_CODE_MISMATCH:\s*seller\s+([^\s]+)\s+is not the company tax code\s+(.+)$/i.exec(raw);
  if (sellerMismatch) {
    const [, sellerMst, companyMst] = sellerMismatch;
    return `MST người bán trên hóa đơn đầu ra (${sellerMst}) không khớp với MST doanh nghiệp (${companyMst.trim()}).`;
  }
  return raw;
}

function translatePdfMismatchItem(raw: string): string {
  const totalMatch = /^TOTAL_AMOUNT_MISMATCH:\s*PDF=([^\s]+)\s+vs\s+XML=([^\s]+)$/i.exec(raw);
  if (totalMatch) {
    return `Tổng tiền trên PDF (${formatAmountFromRaw(totalMatch[1])}) khác với XML gốc (${formatAmountFromRaw(totalMatch[2])}).`;
  }
  const numberMatch = /^INVOICE_NUMBER_MISMATCH:\s*PDF=([^\s]+)\s+vs\s+XML=([^\s]+)$/i.exec(raw);
  if (numberMatch) {
    return `Số hóa đơn trên PDF (${numberMatch[1]}) khác với XML gốc (${numberMatch[2]}).`;
  }
  const mstMatch = /^SELLER_TAX_CODE_MISMATCH:\s*PDF=([^\s]+)\s+vs\s+XML=([^\s]+)$/i.exec(raw);
  if (mstMatch) {
    return `MST người bán trên PDF (${mstMatch[1]}) khác với XML gốc (${mstMatch[2]}).`;
  }
  const serialMatch = /^SERIAL_CODE_MISMATCH:\s*PDF=([^\s]+)\s+vs\s+XML=([^\s]+)$/i.exec(raw);
  if (serialMatch) {
    return `Ký hiệu hóa đơn trên PDF (${serialMatch[1]}) khác với XML gốc (${serialMatch[2]}).`;
  }
  const mccqtMatch = /^MCCQT_MISMATCH:\s*PDF=([^\s]+)\s+vs\s+XML=([^\s]+)$/i.exec(raw);
  if (mccqtMatch) {
    return mccqtMatch[2] === '-'
      ? `PDF có in Mã CQT (${mccqtMatch[1]}) nhưng XML gốc không có mã.`
      : `Mã CQT trên PDF (${mccqtMatch[1]}) khác với XML gốc (${mccqtMatch[2]}).`;
  }
  const buyerTaxCodeMatch = /^BUYER_TAX_CODE_MISMATCH:\s*PDF=(.+) vs XML=(.+)$/i.exec(raw);
  if (buyerTaxCodeMatch) {
    return `MST người mua trên PDF (${describePdfValue(buyerTaxCodeMatch[1])}) khác với XML gốc (${describePdfValue(buyerTaxCodeMatch[2])}).`;
  }
  const buyerNameMatch = /^BUYER_NAME_MISMATCH:\s*PDF=(.+) vs XML=(.+)$/i.exec(raw);
  if (buyerNameMatch) {
    return `Tên người mua trên PDF (${describePdfValue(buyerNameMatch[1])}) khác với XML gốc (${describePdfValue(buyerNameMatch[2])}).`;
  }
  const lineItemsMatch = /^LINE_ITEMS_MISMATCH:\s*LINES=([\d,]+)$/i.exec(raw);
  if (lineItemsMatch) {
    return `Dòng hàng số ${lineItemsMatch[1].split(',').join(', ')} trong XML không có dòng nào trên PDF khớp số lượng, đơn giá và thành tiền.`;
  }
  const extraItemsMatch = /^LINE_ITEMS_EXTRA:\s*COUNT=(\d+)$/i.exec(raw);
  if (extraItemsMatch) {
    return `PDF có thêm ${extraItemsMatch[1]} dòng hàng không có trong XML gốc.`;
  }
  return raw;
}

function describePdfValue(value: string): string {
  return value === '-' ? 'để trống' : value;
}

function translatePdfMismatches(raw: string | undefined): string {
  return (raw ?? '')
    .split(';')
    .map((item) => item.trim())
    .filter(Boolean)
    .map(translatePdfMismatchItem)
    .join(' ');
}

function translateSignatureCheck(check: AuditCheckDto, details: AuditDetailsMap): string {
  const errorCode = details.errorCode;

  switch (errorCode) {
    case 'SELLER_SIGNATURE_MISSING':
      return 'Không tìm thấy chữ ký số của người bán (<DSCKS><NBan><Signature>) trong tệp XML.';
    case 'SIGNATURE_MISSING_INVOICE_REFERENCE':
      if (details.cqtSignature === 'INVALID') {
        return 'Chữ ký số của Cơ quan Thuế (CQT) không hợp lệ: vùng ký không tham chiếu tới dữ liệu hóa đơn gốc (<DLHDon>).';
      }
      return 'Chữ ký số người bán không hợp lệ: vùng ký không bảo vệ nội dung hóa đơn gốc (<DLHDon>), nghi ngờ giả mạo cấu trúc XML.';
    case 'SIGNATURE_MULTIPLE_INVOICE_DATA':
      return `Tệp XML chứa ${details.invoiceDataCount ?? 'nhiều'} phần dữ liệu hóa đơn (<DLHDon>) nhưng chữ ký số chỉ bảo vệ một phần. Phần mềm khác có thể đọc nhầm phần không được ký, nghi ngờ giả mạo cấu trúc XML. Đề nghị lấy lại tệp gốc từ người bán hoặc Cổng hóa đơn điện tử.`;
    case 'SIGNER_CERTIFICATE_MISSING':
      return 'Không tìm thấy chứng thư số (X.509) đi kèm trong chữ ký số của người bán.';
    case 'SIGNATURE_INVALID':
      return 'Chữ ký số người bán KHÔNG HỢP LỆ: nội dung hóa đơn hoặc thời điểm ký đã bị chỉnh sửa sau khi ký.';
    case 'SIGNATURE_MALFORMED':
      return 'Cấu trúc chữ ký số trong tệp XML bị lỗi hoặc không đúng chuẩn XMLDSig.';
    case 'CQT_SIGNATURE_INVALID':
      return 'Chữ ký số của Cơ quan Thuế (CQT) KHÔNG HỢP LỆ: dữ liệu hóa đơn hoặc mã CQT có dấu hiệu bị thay đổi.';
    case 'CQT_CERT_SELF_SIGNED':
      return 'Chữ ký "Cơ quan Thuế" được tạo bằng chứng thư TỰ KÝ, không phải chứng thư do Tổng cục Thuế/Cục Thuế được cấp. Mã CQT và chữ ký CQT trên hóa đơn này có dấu hiệu giả mạo.';
    case 'CQT_CERT_UNTRUSTED':
      return details.untrustedRoot
        ? `Chứng thư của chữ ký Cơ quan Thuế kết thúc ở chứng thư gốc "${details.untrustedRoot}" không có trong kho tin cậy CQT. Mã CQT và chữ ký CQT không được công nhận; nếu đây là Root CA chính thức của Ban Cơ yếu Chính phủ, quản trị viên cần nạp vào thư mục CQT_CA_CERTS_PATH.`
        : 'Chuỗi chứng thư của chữ ký Cơ quan Thuế không hợp lệ. Mã CQT và chữ ký CQT không được công nhận.';
    case 'CQT_ISSUER_MISMATCH':
      return `Chứng thư của chữ ký Cơ quan Thuế ghi đơn vị cấp là "${details.claimedIssuer ?? 'CA trong kho tin cậy CQT'}" nhưng KHÔNG được khóa của đơn vị đó ký: tên đơn vị cấp bị mạo danh.`;
    case 'CQT_CERT_REVOKED':
      return 'Chứng thư của chữ ký Cơ quan Thuế (hoặc CA cấp chứng thư) đã bị THU HỒI.';
    case 'CQT_IDENTITY_MISMATCH':
      return `Chữ ký CQT dùng chứng thư hợp lệ nhưng không cấp cho Cơ quan Thuế (chủ thể: ${details.cqtCertificateSubject ?? 'không rõ'}). Mã CQT và chữ ký CQT không được công nhận.`;
    case 'CQT_TRUST_ANCHOR_MISSING':
      if (details.reason === 'NO_CQT_TRUST_ANCHORS') {
        return 'Chữ ký Cơ quan Thuế toàn vẹn về mặt mật mã nhưng CHƯA xác minh được nguồn gốc: kho tin cậy CQT (CQT_CA_CERTS_PATH) chưa có Root CA của Ban Cơ yếu Chính phủ. Quản trị viên cần nạp Root CA này; trong lúc chờ, cần tra cứu hóa đơn trên Cổng hóa đơn điện tử để đối chiếu mã CQT.';
      }
      return `Chữ ký Cơ quan Thuế toàn vẹn về mặt mật mã nhưng CHƯA xác minh được nguồn gốc: đơn vị cấp "${details.cqtCertificateIssuer ?? 'không rõ'}" chưa nối tới Root CA nào trong kho tin cậy CQT. Cần tra cứu hóa đơn trên Cổng hóa đơn điện tử để đối chiếu mã CQT.`;
    case 'CQT_CODE_MISSING_FOR_CASH_REGISTER':
      return "Hóa đơn máy tính tiền có ký hiệu bắt đầu bằng 'C' nhưng thiếu Mã của Cơ quan Thuế (MCCQT). Mã này nằm ngoài vùng người bán ký nên chữ ký số không phát hiện được việc sửa hoặc xóa mã. Vui lòng tra cứu hóa đơn trên Cổng hóa đơn điện tử để đối chiếu trước khi kê khai.";
    case 'CQT_SIGNATURE_MISSING_FOR_CODED_INVOICE':
      if (details.cqtSignature === 'NOT_PRESENT' && details.mccqtPresent === 'false') {
        return "Hóa đơn có mã (ký hiệu bắt đầu bằng 'C') bị thiếu cả chữ ký số CQT và Mã của Cơ quan Thuế (MCCQT).";
      }
      if (details.cqtSignature === 'NOT_PRESENT') {
        return "Hóa đơn có mã (ký hiệu bắt đầu bằng 'C') bị thiếu chữ ký số xác thực của Cơ quan Thuế (CQT).";
      }
      return "Hóa đơn có mã (ký hiệu bắt đầu bằng 'C') bị thiếu Mã của Cơ quan Thuế (MCCQT).";
    case 'MST_12_TO_10_MAPPING_FAILED': {
      const certTax = details.certificateTaxCode ?? 'không rõ';
      const certCn = details.certificateCommonName ?? 'không rõ';
      return `MST người bán không khớp với MST trên chứng thư số (${certTax}) và tên chủ thể chứng thư ('${certCn}') cũng không trùng khớp với tên người bán.`;
    }
    case 'SIGNER_TAX_CODE_MISMATCH': {
      const certTax = details.certificateTaxCode ?? 'không rõ';
      return `Chứng thư số ký hóa đơn thuộc về đơn vị có MST ${certTax}, không khớp với MST người bán trên hóa đơn.`;
    }
    case 'SIGNER_TAX_CODE_NOT_IN_CERTIFICATE': {
      const certCn = details.certificateCommonName;
      return certCn
        ? `Chứng thư số không chứa thông tin MST và tên chủ thể ('${certCn}') không khớp tên người bán — kế toán cần kiểm tra lại.`
        : 'Chứng thư số không chứa thông tin MST và không khớp tên người bán — kế toán cần kiểm tra lại.';
    }
    default:
      break;
  }

  if (check.status === 'PASS') {
    if (details.identityCode === 'MST_12_TO_10_MAPPED') {
      const certTax = details.certificateTaxCode ? ` (${details.certificateTaxCode})` : '';
      return `Chữ ký số hợp lệ. Đã tự động khớp CCCD/MST 12 số của hộ kinh doanh với MST 10 số${certTax} trên chứng thư số.`;
    }
    if (details.identityCode === 'SIGNER_BRANCH_TAX_CODE_MATCHED') {
      const certTax = details.certificateTaxCode ? ` (MST ${details.certificateTaxCode})` : '';
      return `Chữ ký số hợp lệ — hóa đơn được ký bằng chứng thư số của đơn vị chủ quản${certTax}.`;
    }
    if (details.identityCode === 'CERT_TAX_CODE_ABSENT_CN_MATCHED') {
      return 'Chữ ký số hợp lệ (chứng thư số không ghi MST nhưng tên chủ thể khớp với tên người bán).';
    }
    if (details.cqtSignature === 'VALID') {
      return 'Chữ ký số người bán và chữ ký số Cơ quan Thuế (CQT) đều hợp lệ; chứng thư CQT thuộc kho tin cậy CQT, dữ liệu hóa đơn toàn vẹn.';
    }
    if (details.cqtSignature === 'NOT_REQUIRED_CASH_REGISTER') {
      return 'Chữ ký số người bán hợp lệ (hóa đơn khởi tạo từ máy tính tiền không bắt buộc chữ ký số CQT).';
    }
    return 'Chữ ký số người bán hợp lệ, nội dung hóa đơn chưa bị chỉnh sửa sau khi ký.';
  }

  return check.message;
}

function translateSigningTimeCheck(check: AuditCheckDto, details: AuditDetailsMap): string {
  const errorCode = details.errorCode;
  const signingTimeText = details.signingTimeUtc ? formatDateTimeVn(details.signingTimeUtc) : details.signingTimeLocal;
  const issueDateText = details.issueDate ? formatDate(details.issueDate) : undefined;

  switch (errorCode) {
    case 'SIGNING_TIME_MISSING':
      return 'Không tìm thấy thông tin thời điểm ký số (SigningTime) trong chữ ký của người bán.';
    case 'SIGNING_TIME_NOT_SIGNED':
      return 'Thời điểm ký số trong tệp XML KHÔNG nằm trong phần dữ liệu được chữ ký số bảo vệ, nên có thể đã bị chỉnh sửa và hệ thống không sử dụng giá trị này. Hiệu lực chứng thư số được kiểm tra tại thời điểm hiện tại. Kế toán nên đối chiếu với người bán hoặc tra cứu hóa đơn trên Cổng thông tin hóa đơn điện tử.';
    case 'SIGNING_TIME_AMBIGUOUS':
      return 'Chữ ký số chứa nhiều thời điểm ký mâu thuẫn nhau nên hệ thống không thể xác định thời điểm ký thực tế. Đề nghị liên hệ người bán để được cung cấp lại tệp XML hợp lệ.';
    case 'SIGNING_TIME_UNPARSEABLE':
      return 'Thời điểm ký số (SigningTime) trong tệp XML không đúng định dạng ngày giờ hợp lệ.';
    case 'SIGNER_CERTIFICATE_MISSING':
      return 'Có thời điểm ký số nhưng thiếu chứng thư số đính kèm để đối chiếu thời hạn hiệu lực.';
    case 'SIGNING_TIME_OUTSIDE_CERT_VALIDITY': {
      const notBefore = details.certNotBeforeUtc ? formatDateTimeVn(details.certNotBeforeUtc) : '—';
      const notAfter = details.certNotAfterUtc ? formatDateTimeVn(details.certNotAfterUtc) : '—';
      return `Hóa đơn được ký ngoài thời hạn hiệu lực của chứng thư số (ký lúc ${signingTimeText ?? '—'}, hiệu lực từ ${notBefore} đến ${notAfter}).`;
    }
    case 'SIGNED_BEFORE_ISSUE_DATE':
      return `Hóa đơn được ký số vào ${signingTimeText ?? 'thời điểm sớm hơn'}, trước ngày lập hóa đơn (${issueDateText ?? '—'}). Kế toán cần kiểm tra lại.`;
    case 'SIGNING_DELAYED': {
      const delayDays = details.delayDays ?? 'nhiều';
      return `Hóa đơn được ký số chậm ${delayDays} ngày so với ngày lập hóa đơn (${issueDateText ?? '—'}). Cần lưu ý rủi ro thời điểm lập hóa đơn.`;
    }
    default:
      break;
  }

  if (check.status === 'PASS') {
    if (details.ignoredUnsignedSigningTimeCount) {
      return `Thời điểm ký số đã được chữ ký bảo vệ (${signingTimeText ?? '—'}) và hợp lệ. Hệ thống đã bỏ qua ${details.ignoredUnsignedSigningTimeCount} thẻ thời điểm ký nằm ngoài vùng ký.`;
    }
    if (signingTimeText && issueDateText) {
      return `Thời điểm ký số (${signingTimeText}) nằm trong thời hạn hiệu lực của chứng thư số và phù hợp với ngày lập (${issueDateText}).`;
    }
    return 'Thời điểm ký số hợp lệ, nằm trong thời hạn hiệu lực chứng thư số và phù hợp ngày lập hóa đơn.';
  }

  return check.message;
}

function translateCaChainCheck(check: AuditCheckDto, details: AuditDetailsMap): string {
  const errorCode = details.errorCode;

  if (errorCode === 'CA_CERT_REVOKED') {
    return 'Chứng thư số của người bán (hoặc của CA trung gian) ĐÃ BỊ THU HỒI bởi tổ chức cung cấp chữ ký số. Hóa đơn không đủ điều kiện hợp lệ — đề nghị liên hệ người bán để được lập lại hóa đơn bằng chứng thư số còn hiệu lực.';
  }

  if (errorCode === 'CA_CERT_REVOKED_AFTER_SIGNING') {
    const revokedAtText = details.revocationDateUtc ? ` vào ${formatDateTimeVn(details.revocationDateUtc)}` : '';
    return `Chứng thư số hợp lệ và chưa bị thu hồi tại thời điểm ký, nhưng tổ chức cung cấp chữ ký số đã THU HỒI chứng thư${revokedAtText} (sau thời điểm ký). Vì thời điểm ký do người ký tự khai báo, cần kiểm tra thủ công với người bán trước khi kê khai.`;
  }

  if (errorCode === 'CA_REVOCATION_EVIDENCE_EXPIRED') {
    return 'Chuỗi chứng thư số được tin cậy tại thời điểm ký, nhưng một chứng thư trong chuỗi nay đã hết hạn và tổ chức cấp không còn công bố dữ liệu thu hồi đủ để chứng minh trạng thái của chứng thư lúc ký. Đây không phải lỗi kết nối, chạy lại hậu kiểm sẽ không thay đổi kết quả. Vui lòng đối chiếu thủ công với người bán hoặc nhà cung cấp chữ ký số trước khi kê khai.';
  }

  if (errorCode === 'CA_REVOCATION_UNKNOWN' && details.revocationCheck === 'INCONCLUSIVE') {
    return 'Chuỗi chứng thư số được tin cậy, nhưng nhà cung cấp chữ ký số không cung cấp dữ liệu thu hồi (OCSP/CRL) dùng được để xác minh chứng thư. Vui lòng tra cứu thủ công trước khi kê khai.';
  }

  if (errorCode === 'CA_REVOCATION_UNKNOWN') {
    return 'Chuỗi chứng thư số được tin cậy, nhưng hệ thống chưa xác minh được chứng thư có bị thu hồi hay không do không kết nối được máy chủ tra cứu thu hồi (OCSP/CRL) của nhà cung cấp chữ ký số. Vui lòng bấm "Chạy lại hậu kiểm" sau ít phút hoặc tra cứu thủ công trước khi kê khai.';
  }

  if (errorCode === 'CA_REVOCATION_NOT_CHECKED') {
    return 'Chuỗi chứng thư số được tin cậy, nhưng hệ thống đang được cấu hình TẮT kiểm tra thu hồi chứng thư (OCSP/CRL). Chưa thể khẳng định chứng thư còn hiệu lực — vui lòng liên hệ quản trị viên hệ thống.';
  }

  if (errorCode === 'CA_ISSUER_MISMATCH') {
    const issuerText = details.claimedIssuer ? ` "${details.claimedIssuer}"` : '';
    return `CẢNH BÁO GIẢ MẠO: Chứng thư số ghi đơn vị cấp là CA${issuerText} nhưng KHÔNG được ký bởi khóa của CA thật có trong kho tin cậy Việt Nam. Đây là dấu hiệu chứng thư giả mạo tên tổ chức cung cấp chữ ký số — hóa đơn không hợp lệ, không sử dụng để kê khai.`;
  }

  if (errorCode === 'CA_UNTRUSTED_ROOT') {
    const rootText = details.untrustedRoot ? ` "${details.untrustedRoot}"` : '';
    return `Chuỗi chứng thư số kết thúc tại chứng thư tự ký${rootText} KHÔNG thuộc danh sách CA gốc được tin cậy của Việt Nam (chứng thư tự cấp hoặc CA không được cấp phép). Hóa đơn không hợp lệ — đề nghị người bán ký lại bằng chứng thư số do tổ chức được cấp phép phát hành.`;
  }

  if (errorCode === 'CA_CHAIN_INVALID') {
    const statusText = details.chainStatus ? ` (${details.chainStatus})` : '';
    return `Chuỗi chứng thư số KHÔNG HỢP LỆ tại thời điểm ký — chứng thư có thể đã bị thu hồi, hết hạn hoặc sai chữ ký CA${statusText}.`;
  }

  if (errorCode === 'CA_UNKNOWN_ISSUER') {
    const issuerText = details.unknownIssuer ? ` "${details.unknownIssuer}"` : '';
    const similarText = details.similarTrustedCa
      ? ` CẢNH BÁO: tên đơn vị cấp trùng với CA "${details.similarTrustedCa}" trong kho nhưng thông tin định danh khác nhau — có dấu hiệu mạo danh.`
      : '';
    return `CHƯA XÁC MINH ĐƯỢC NGƯỜI KÝ: chứng thư số do đơn vị${issuerText} cấp, đơn vị này KHÔNG có trong kho CA tin cậy (certs/vn-ca/) của hệ thống.${similarText} Bất kỳ ai cũng có thể tự tạo một CA như vậy, nên chữ ký khớp không chứng minh hóa đơn do người bán phát hành. Không kê khai cho tới khi quản trị viên xác nhận đây là CA được cấp phép và bổ sung chứng thư vào kho, sau đó bấm "Chạy lại hậu kiểm".`;
  }

  if (errorCode === 'CA_UNVERIFIED_OFFLINE') {
    switch (details.reason) {
      case 'SIGNER_CERTIFICATE_MISSING':
        return 'Không tìm thấy chứng thư số người bán trong tệp XML nên không thể kiểm tra chuỗi tin cậy CA.';
      case 'NO_TRUST_ANCHORS':
        return 'Máy chủ chưa có chứng thư gốc VN Root CA để kiểm tra chuỗi tin cậy. Chữ ký số vẫn đã được xác thực toàn vẹn độc lập.';
      case 'CHAIN_BUILD_ERROR':
        return 'Không thể dựng chuỗi chứng thư số CA (thiếu chứng thư trung gian hoặc chứng thư không hỗ trợ).';
      default:
        return 'Chưa thể xác thực đầy đủ chuỗi chứng thư số CA (thiếu chứng thư gốc/trung gian hoặc không kết nối được máy chủ OCSP/CRL).';
    }
  }

  if (check.status === 'PASS') {
    return 'Chuỗi chứng thư số hợp lệ, được tin cậy bởi hệ thống CA Việt Nam tại thời điểm ký và chưa bị thu hồi.';
  }

  return check.message;
}

function translateMathCheck(check: AuditCheckDto, details: AuditDetailsMap): string {
  const errorCode = details.errorCode;
  const currencyCode = details.currencyCode ?? 'VND';

  if (errorCode === 'MATH_DISCREPANCY') {
    const rawViolations = details.violations
      ? details.violations.split(';').map((s) => s.trim()).filter(Boolean)
      : [];
    if (rawViolations.length > 0) {
      const translated = rawViolations.map((item) => translateMathViolation(item, currencyCode));
      return `Phát hiện ${translated.length} sai lệch công thức kế toán: ${translated.join(' ')}`;
    }
    if (details.computedTotal && details.declaredTotal) {
      return `Sai lệch công thức kế toán: tổng tiền tính toán (${formatAmountFromRaw(details.computedTotal, currencyCode)}) khác tổng tiền trên hóa đơn (${formatAmountFromRaw(details.declaredTotal, currencyCode)}).`;
    }
    return 'Phát hiện sai lệch công thức thành tiền, thuế GTGT hoặc tổng tiền thanh toán trên hóa đơn.';
  }

  if (
    errorCode === 'EXCHANGE_RATE_MISSING' ||
    errorCode === 'TOTAL_AMOUNT_MISSING' ||
    errorCode === 'BUYER_TAX_CODE_MISSING' ||
    errorCode === 'BUYER_TAX_CODE_MISMATCH' ||
    errorCode === 'SELLER_TAX_CODE_MISSING' ||
    errorCode === 'SELLER_TAX_CODE_MISMATCH'
  ) {
    const rawWarnings = details.warnings
      ? details.warnings.split(';').map((s) => s.trim()).filter(Boolean)
      : [];
    if (rawWarnings.length > 0) {
      return rawWarnings.map(translateMathWarning).join(' ');
    }
    return translateMathWarning(errorCode);
  }

  if (check.status === 'PASS') {
    const rateSummaryNote = details.vatRateSummary === 'MATCHED' ? ' Bảng tổng hợp theo từng thuế suất (<LTSuat>) khớp chi tiết hàng hóa.' : '';
    if (details.declaredTotal && currencyCode !== 'VND' && details.totalAmountVnd) {
      return `Công thức thành tiền từng dòng, thuế GTGT và tổng tiền thanh toán (${formatAmountFromRaw(details.declaredTotal, currencyCode)}, quy đổi ${formatAmountFromRaw(details.totalAmountVnd)} theo tỷ giá ${details.exchangeRate ?? '—'}) khớp chính xác.${rateSummaryNote}`;
    }
    if (details.declaredTotal) {
      return `Công thức thành tiền từng dòng, thuế GTGT và tổng tiền thanh toán (${formatAmountFromRaw(details.declaredTotal, currencyCode)}) khớp chính xác.${rateSummaryNote}`;
    }
    return 'Công thức thành tiền từng dòng, thuế GTGT và tổng tiền thanh toán hoàn toàn khớp chính xác.';
  }

  return check.message;
}

function translateTaxCodeCheck(check: AuditCheckDto, details: AuditDetailsMap): string {
  const errorCode = details.errorCode;
  const taxCode = details.taxCode;

  switch (errorCode) {
    case 'SELLER_TAX_CODE_MISSING':
      return 'Hóa đơn bị thiếu Mã số thuế (MST) của người bán.';
    case 'INVALID_TAX_CODE_FORMAT':
      return `MST người bán${taxCode ? ` '${taxCode}'` : ''} không đúng định dạng chuẩn Việt Nam (10 số, 10-3 số hoặc CCCD 12 số).`;
    case 'VIETQR_UNAVAILABLE':
      return `Không thể tra cứu MST${taxCode ? ` '${taxCode}'` : ''} qua VietQR (${translateExternalReason(details.reason)}). Vui lòng bấm "Kiểm tra lại" sau.`;
    case 'TAX_CODE_NOT_FOUND':
      return `Không tìm thấy MST${taxCode ? ` '${taxCode}'` : ''} trong danh bạ doanh nghiệp VietQR (có thể là hộ kinh doanh cá thể hoặc MST mới cấp).`;
    case 'SELLER_NAME_MISMATCH': {
      const sellerName = details.sellerName ?? '—';
      const registeredName = details.registeredName ?? '—';
      return `Tên người bán trên hóa đơn ('${sellerName}') khác với tên đăng ký tại VietQR ('${registeredName}'). Kế toán nên kiểm tra lại.`;
    }
    default:
      break;
  }

  if (check.status === 'PASS') {
    const cacheNote = details.fromCache === 'true' ? ' (từ bộ nhớ đệm)' : '';
    return `MST người bán${taxCode ? ` '${taxCode}'` : ''} đang hoạt động và tên đơn vị khớp với dữ liệu đăng ký${cacheNote}.`;
  }

  if (check.status === 'UNVERIFIED_EXTERNAL') {
    return 'Chưa thể tra cứu trạng thái MST người bán từ dịch vụ bên ngoài. Vui lòng thử lại sau.';
  }

  return check.message;
}

function translatePdfCrossCheck(check: AuditCheckDto, details: AuditDetailsMap): string {
  const errorCode = details.errorCode;

  if (details.status === 'PENDING_XML') {
    return 'Đã lưu bản thể hiện PDF. Đang chờ tải lên tệp XML gốc để xác thực chữ ký số và đối chiếu dữ liệu.';
  }

  if (errorCode === 'PDF_SCANNED_MANUAL_REVIEW' || details.status === 'MANUAL_REVIEW') {
    return 'Tệp PDF là bản scan/hình ảnh hoặc thiếu khóa nhận diện nên không thể đọc tự động. Cần nhập thông tin thủ công.';
  }

  if (errorCode === 'PDF_XML_TAMPER_MISMATCH') {
    const rawMismatches = details.mismatches
      ? details.mismatches.split(';').map((s) => s.trim()).filter(Boolean)
      : [];
    if (rawMismatches.length > 0) {
      const translated = rawMismatches.map(translatePdfMismatchItem);
      return `CẢNH BÁO SAI LỆCH PDF ↔ XML: Bản thể hiện PDF không khớp tệp XML gốc. ${translated.join(' ')}`;
    }
    return 'CẢNH BÁO SAI LỆCH PDF ↔ XML: Nội dung trên bản PDF không khớp với hóa đơn XML gốc (nghi ngờ chỉnh sửa PDF).';
  }

  if (errorCode === 'PDF_CONTENT_MISMATCH') {
    return `NGƯỜI MUA HOẶC HÀNG HÓA TRÊN PDF KHÁC XML: ${translatePdfMismatches(details.mismatches)} Có thể PDF đã bị sửa hoặc được trình bày theo mẫu mà hệ thống chưa đọc đúng. Vui lòng so sánh PDF với dữ liệu XML bên cạnh và chỉ dùng số liệu của XML gốc.`;
  }

  if (errorCode === 'PDF_MCCQT_MISMATCH') {
    return `LỆCH MÃ CQT GIỮA PDF VÀ XML: ${translatePdfMismatchItem(details.mismatches ?? '')} Mã này nằm ngoài vùng người bán ký nên chữ ký số không phát hiện được việc sửa hoặc xóa mã. Vui lòng tra cứu hóa đơn trên Cổng hóa đơn điện tử để đối chiếu trước khi kê khai.`;
  }

  if (errorCode === 'PDF_PARTIAL_EXTRACTION') {
    const missingLabel = translatePdfFieldList(details.missingFields);
    return `Không đọc được đầy đủ một số trường trên PDF (${missingLabel}); các thông tin trích xuất được đều khớp với XML gốc.`;
  }

  if (check.status === 'PASS') {
    const comparedLabel = translatePdfFieldList(
      details.comparedFields ?? 'seller_tax_code, serial_code, invoice_number, total_amount',
    );
    return `Chữ trên PDF khớp với tệp XML gốc ở các trường: ${comparedLabel}. ${PDF_TEXT_ONLY_NOTE}`;
  }

  return check.message;
}

export function translateAuditCheckMessage(check: AuditCheckDto): string {
  const details = parseAuditDetails(check.detailsJson) ?? {};

  switch (check.checkCode) {
    case 'SIGNATURE':
      return translateSignatureCheck(check, details);
    case 'SIGNING_TIME':
      return translateSigningTimeCheck(check, details);
    case 'CA_CHAIN':
      return translateCaChainCheck(check, details);
    case 'MATH':
      return translateMathCheck(check, details);
    case 'TAX_CODE':
      return translateTaxCodeCheck(check, details);
    case 'PDF_CROSSCHECK':
      return translatePdfCrossCheck(check, details);
    default:
      return check.message;
  }
}

function formatDetailValue(key: string, value: string, currencyCode: string): string {
  if (CURRENCY_DETAIL_KEYS.has(key)) {
    return formatAmountFromRaw(value, currencyCode);
  }
  if (key === 'totalAmountVnd') {
    return formatAmountFromRaw(value);
  }
  if (key === 'exchangeRate') {
    const rate = parseNumericString(value);
    return rate !== null ? formatNumber(rate) : value;
  }
  if (key === 'vatRateSummary') {
    switch (value) {
      case 'MATCHED':
        return 'Khớp chi tiết hàng hóa';
      case 'MISMATCHED':
        return 'Không khớp chi tiết hàng hóa';
      case 'SKIPPED':
        return 'Bỏ qua (có dòng hàng không ghi thuế suất)';
      case 'NOT_PRESENT':
        return 'Hóa đơn không có bảng tổng hợp';
      default:
        return value;
    }
  }
  if (DATETIME_DETAIL_KEYS.has(key)) {
    return formatDateTimeVn(value);
  }
  if (key === 'issueDate') {
    return formatDate(value);
  }
  if (key === 'isCashRegister' || key === 'mccqtPresent' || key === 'fromCache') {
    return value === 'true' ? 'Có' : 'Không';
  }
  if (key === 'sellerSignature') {
    return value === 'VALID' ? 'Hợp lệ' : 'Không hợp lệ';
  }
  if (key === 'cqtSignature') {
    if (value === 'VALID') return 'Hợp lệ';
    if (value === 'INVALID') return 'Không hợp lệ';
    if (value === 'NOT_REQUIRED_CASH_REGISTER') return 'Không bắt buộc (Máy tính tiền)';
    if (value === 'NOT_PRESENT') return 'Không có';
  }
  if (key === 'signingTimeCoverage') {
    switch (value) {
      case 'Signed':
        return 'Được chữ ký số bảo vệ';
      case 'NotSigned':
        return 'Nằm ngoài vùng ký (không tin cậy)';
      case 'Missing':
        return 'Không có';
      case 'Ambiguous':
        return 'Nhiều giá trị mâu thuẫn';
      default:
        return value;
    }
  }
  if (key === 'revocationCheck') {
    switch (value) {
      case 'VERIFIED':
        return 'Đã kiểm tra — chưa bị thu hồi';
      case 'REVOKED':
        return 'Đã bị thu hồi';
      case 'REVOKED_AFTER_SIGNING':
        return 'Bị thu hồi sau thời điểm ký';
      case 'UNAVAILABLE':
        return 'Chưa xác minh được (không kết nối được OCSP/CRL)';
      case 'INCONCLUSIVE':
        return 'Chưa xác minh được (dữ liệu thu hồi không đủ để kết luận)';
      case 'DISABLED_BY_CONFIG':
        return 'Không kiểm tra (đang tắt trong cấu hình)';
      default:
        return value;
    }
  }
  if (key === 'revocationMode') {
    switch (value) {
      case 'Online':
        return 'Trực tuyến (OCSP/CRL)';
      case 'Offline':
        return 'Ngoại tuyến (CRL lưu sẵn)';
      case 'NoCheck':
        return 'Tắt kiểm tra';
      default:
        return value;
    }
  }
  if (key === 'missingFields' || key === 'comparedFields') {
    return translatePdfFieldList(value);
  }
  if (key === 'violations') {
    return value
      .split(';')
      .map((item) => translateMathViolation(item.trim(), currencyCode))
      .filter(Boolean)
      .join(' ');
  }
  if (key === 'warnings') {
    return value
      .split(';')
      .map((item) => translateMathWarning(item.trim()))
      .filter(Boolean)
      .join(' ');
  }
  if (key === 'mismatches') {
    return value
      .split(';')
      .map((item) => translatePdfMismatchItem(item.trim()))
      .filter(Boolean)
      .join(' ');
  }
  if (key === 'cqtCertificateTrust') {
    return CQT_TRUST_VALUE_LABELS[value] ?? value;
  }
  if (key === 'cqtRevocationCheck') {
    return formatDetailValue('revocationCheck', value, currencyCode);
  }
  if (key === 'reason') {
    return CQT_TRUST_REASON_LABELS[value] ?? translateExternalReason(value);
  }
  return value;
}

export function formatAuditDetailEntries(detailsJson: string | null): FormattedDetailEntry[] {
  const details = parseAuditDetails(detailsJson);
  if (!details) {
    return [];
  }

  const currencyCode = details.currencyCode ?? 'VND';
  return Object.entries(details).map(([key, rawValue]) => ({
    key,
    label: DETAIL_KEY_LABELS[key] ?? key,
    value: formatDetailValue(key, rawValue, currencyCode),
    isCode: CODE_VALUE_KEYS.has(key),
  }));
}

export function translateReconciliationMismatch(item: ReconciliationMismatchItemDto): string {
  switch (item.reasonCode) {
    case 'MISSING_IN_GDT':
      return 'Hóa đơn có trong hệ thống nội bộ nhưng không tìm thấy trên dữ liệu xuất từ Cổng Tổng cục Thuế (CQT). Cần kiểm tra lại kỳ kê khai hoặc trạng thái phát hành hóa đơn.';
    case 'AMOUNT_MISMATCH': {
      const internalText = formatCurrency(item.internalTotalAmount);
      const gdtText = item.gdtTotalAmount !== null ? formatCurrency(item.gdtTotalAmount) : '—';
      const diffText =
        item.gdtTotalAmount !== null
          ? ` (chênh lệch ${formatCurrency(Math.abs(item.internalTotalAmount - item.gdtTotalAmount))})`
          : '';
      return `Lệch tổng tiền thanh toán: Hệ thống nội bộ ghi nhận ${internalText}, trong khi Cổng Thuế (CQT) ghi nhận ${gdtText}${diffText}.`;
    }
    case 'STATUS_MISMATCH_GDT_CANCELLED':
      return `Hóa đơn đã bị hủy trên Cổng Thuế (trạng thái CQT: ${item.gdtStatus || 'Đã hủy'}) nhưng hệ thống nội bộ vẫn ghi nhận Hóa đơn gốc. Cần loại trừ khỏi kê khai thuế.`;
    case 'STATUS_MISMATCH_GDT_REPLACED':
      return `Hóa đơn đã bị thay thế trên Cổng Thuế (trạng thái CQT: ${item.gdtStatus || 'Bị thay thế'}) nhưng hệ thống nội bộ vẫn ghi nhận Hóa đơn gốc. Cần tải hóa đơn thay thế để tránh tính trùng.`;
    default:
      return item.reasonMessage;
  }
}

export function translateUploadWarning(warning: string): string {
  const trimmed = warning.trim();

  if (trimmed === 'CQT_SIGNATURE_NOT_REQUIRED_CASH_REGISTER') {
    return 'Hóa đơn máy tính tiền (không bắt buộc chữ ký số CQT).';
  }
  if (trimmed === 'CQT_CODE_MISSING_FOR_CASH_REGISTER') {
    return 'Hóa đơn máy tính tiền thiếu Mã của Cơ quan Thuế (MCCQT).';
  }
  if (trimmed === 'CQT_SIGNATURE_NOT_PRESENT') {
    return 'Hóa đơn không có mã của CQT (không đính kèm chữ ký số CQT).';
  }
  if (trimmed === 'CQT_SIGNATURE_MISSING_FOR_CODED_INVOICE') {
    return 'Hóa đơn có mã bị thiếu chữ ký số hoặc Mã của Cơ quan Thuế (MCCQT).';
  }
  if (trimmed === 'CQT_TRUST_ANCHOR_MISSING') {
    return 'Chưa xác minh được chứng thư của chữ ký Cơ quan Thuế (kho tin cậy CQT thiếu Root CA).';
  }
  if (CQT_TRUST_VALUE_LABELS[trimmed] && trimmed !== 'CQT_CERT_TRUSTED') {
    return `Chữ ký Cơ quan Thuế không được công nhận: ${CQT_TRUST_VALUE_LABELS[trimmed].toLowerCase()}.`;
  }
  if (trimmed === 'CERT_TAX_CODE_ABSENT_CN_MATCHED') {
    return 'Chứng thư số không chứa MST; đã khớp tên chủ thể (CN) với tên người bán.';
  }
  if (trimmed.startsWith('MST_12_TO_10_MAPPED:')) {
    const mapping = trimmed.slice('MST_12_TO_10_MAPPED:'.length).trim();
    return `Đã khớp CCCD 12 số với MST 10 số trên chứng thư số (${mapping.replace('(legacy tax code matched)', 'khớp MST cũ').replace('(CN matched)', 'khớp tên chủ thể')}).`;
  }
  if (trimmed.startsWith('BRANCH_TAX_CODE_MATCHED:')) {
    const mapping = trimmed.slice('BRANCH_TAX_CODE_MATCHED:'.length).trim();
    return `Hóa đơn chi nhánh được ký bằng chứng thư số của đơn vị chủ quản (${mapping}).`;
  }
  if (trimmed === 'SCANNED_OR_IMAGE_ONLY_PDF') {
    return 'Tệp PDF dạng ảnh scan không đọc được chữ — cần nhập thông tin hóa đơn thủ công.';
  }
  if (trimmed.startsWith('PDF_FILENAME_CONTENT_MISMATCH:')) {
    const xmlName = trimmed.slice('PDF_FILENAME_CONTENT_MISMATCH:'.length).trim();
    return `Tệp PDF trùng tên với ${xmlName} nhưng nội dung là của một hóa đơn khác, nên KHÔNG được ghép vào hóa đơn đó. Vui lòng kiểm tra lại tệp PDF (có thể bị tráo hoặc đặt nhầm tên).`;
  }
  if (trimmed === 'PDF_SELLER_TAX_CODE_NOT_FOUND') {
    return 'Không trích xuất được MST người bán từ tệp PDF.';
  }
  if (trimmed === 'PDF_SERIAL_OR_NUMBER_NOT_FOUND') {
    return 'Không trích xuất được ký hiệu hoặc số hóa đơn từ tệp PDF.';
  }
  if (trimmed === 'PDF_TOTAL_AMOUNT_NOT_FOUND') {
    return 'Không trích xuất được tổng tiền thanh toán từ tệp PDF.';
  }
  if (trimmed.startsWith('RELATED_INVOICE_REPLACEMENT:')) {
    const key = trimmed.slice('RELATED_INVOICE_REPLACEMENT:'.length).trim();
    return `Hóa đơn thay thế cho hóa đơn ${key}. Hóa đơn gốc chỉ chuyển sang "Đã bị thay thế" khi đã có trong hệ thống và hóa đơn này không bị đánh giá "Không hợp lệ".`;
  }
  if (trimmed.startsWith('RELATED_INVOICE_ADJUSTMENT:')) {
    const key = trimmed.slice('RELATED_INVOICE_ADJUSTMENT:'.length).trim();
    return `Hóa đơn điều chỉnh — đã liên kết với hóa đơn gốc (${key}).`;
  }
  if (trimmed === 'RELATED_INVOICE_REFERENCE_INCOMPLETE') {
    return 'Thông tin tham chiếu hóa đơn bị thay thế/điều chỉnh (<TTHDLQuan>) không đầy đủ.';
  }
  if (trimmed.startsWith('RELATED_INVOICE_NATURE_UNKNOWN:')) {
    return `Không nhận diện được loại hóa đơn liên quan (${trimmed.slice('RELATED_INVOICE_NATURE_UNKNOWN:'.length).trim()}).`;
  }
  if (trimmed.startsWith('BUYER_TAX_CODE_CHECK_SKIPPED') || trimmed.startsWith('SELLER_TAX_CODE_CHECK_SKIPPED')) {
    return 'Bỏ qua đối chiếu MST doanh nghiệp do chưa cấu hình MST trong Cài đặt doanh nghiệp.';
  }
  if (trimmed.startsWith('MISSING_TOTAL_AMOUNT')) {
    return 'Tệp XML bị thiếu thẻ tổng tiền thanh toán (<TgTTTBSo>).';
  }
  const missingItemLine = /^LINE_(\d+)_MISSING_ITEM_NAME$/i.exec(trimmed);
  if (missingItemLine) {
    return `Dòng hàng hóa số ${missingItemLine[1]} bị thiếu tên hàng hóa, dịch vụ.`;
  }
  if (trimmed.startsWith('INVALID_DECIMAL:')) {
    return `Giá trị số trong tệp XML không hợp lệ (${trimmed.slice('INVALID_DECIMAL:'.length).trim()}).`;
  }
  const mccqtWarning = /\(PDF_MCCQT_MISMATCH\):\s*(.+)$/.exec(trimmed);
  if (mccqtWarning) {
    return `Lệch Mã CQT giữa PDF và XML: ${translatePdfMismatchItem(mccqtWarning[1])}`;
  }
  if (trimmed.includes('PDF_XML_TAMPER_MISMATCH')) {
    const idx = trimmed.indexOf(':');
    const detail = idx >= 0 ? trimmed.slice(idx + 1).trim() : '';
    const translatedDetail = detail ? translatePdfMismatchItem(detail) : '';
    return `Cảnh báo sai lệch PDF ↔ XML: ${translatedDetail || 'Nội dung PDF không khớp với tệp XML gốc.'}`;
  }
  if (trimmed.startsWith('PDF appears to be a scanned/image-only file')) {
    return 'Tệp PDF là bản scan/hình ảnh không trích xuất được chữ — cần kiểm tra thủ công.';
  }
  const partialPdfMatch = /^Some fields could not be extracted from PDF \(([^)]+)\)/i.exec(trimmed);
  if (partialPdfMatch) {
    return `Không đọc được một số trường trên PDF (${translatePdfFieldList(partialPdfMatch[1])}); các trường đọc được đều khớp XML gốc.`;
  }

  return trimmed;
}

export function translateUploadRejectedFile(item: RejectedFileItemDto): TranslatedRejectedFile {
  switch (item.errorCode) {
    case 'DUPLICATE_INVOICE':
      return {
        codeLabel: 'Trùng hóa đơn',
        message: 'Hóa đơn này đã tồn tại bản XML hợp lệ trong hệ thống (chống trùng lặp hóa đơn).',
      };
    case 'DIRECTION_MISMATCH':
      return {
        codeLabel: 'Sai chiều hóa đơn',
        message: item.reason,
      };
    case 'INVALID_MAGIC_BYTES':
      return {
        codeLabel: 'Sai định dạng tệp',
        message: 'Định dạng tệp thực tế không hợp lệ hoặc phần mở rộng bị giả mạo (chỉ chấp nhận XML, PDF, ZIP hợp lệ).',
      };
    case 'FILE_TOO_LARGE':
      return {
        codeLabel: 'Quá dung lượng',
        message: 'Tệp vượt quá giới hạn dung lượng tối đa cho phép (10 MB/tệp).',
      };
    case 'EMPTY_FILE':
      return {
        codeLabel: 'Tệp rỗng',
        message: 'Tệp tải lên không có dữ liệu (0 byte).',
      };
    case 'INVALID_ZIP_ARCHIVE':
      return {
        codeLabel: 'ZIP không đọc được',
        message:
          'Gói ZIP bị hỏng hoặc dùng kiểu nén không được hỗ trợ. Vui lòng nén lại bằng định dạng ZIP thông thường.',
      };
    case 'ZIP_PASSWORD_PROTECTED':
      return {
        codeLabel: 'ZIP có mật khẩu',
        message: 'Gói ZIP có đặt mật khẩu nên không đọc được. Vui lòng nén lại không đặt mật khẩu.',
      };
    case 'PDF_UNREADABLE':
      return {
        codeLabel: 'PDF không mở được',
        message:
          'Tệp PDF bị hỏng hoặc không phải là tài liệu PDF thật nên không mở được. Vui lòng lấy lại tệp gốc và tải lên lại.',
      };
    case 'FILE_PROCESSING_FAILED':
      return {
        codeLabel: 'Không xử lý được',
        message:
          'Hệ thống không xử lý hoặc không lưu được tệp này; các tệp khác trong lô không bị ảnh hưởng. Vui lòng kiểm tra lại tệp và tải lên lại riêng tệp này.',
      };
    case 'NESTED_ZIP_NOT_ALLOWED':
      return {
        codeLabel: 'ZIP lồng nhau',
        message: 'Không cho phép tệp nén ZIP lồng bên trong tệp ZIP.',
      };
    case 'ZIP_SLIP_DETECTED':
      return {
        codeLabel: 'Lỗi bảo mật ZIP',
        message: 'Phát hiện đường dẫn không an toàn (Zip Slip) trong gói nén ZIP.',
      };
    case 'ZIP_BOMB_DETECTED':
      return {
        codeLabel: 'Quá dung lượng giải nén',
        message: 'Tổng dung lượng giải nén của gói ZIP vượt quá giới hạn an toàn (50 MB).',
      };
    case 'ZIP_TOO_MANY_ENTRIES':
      return {
        codeLabel: 'Quá nhiều tệp trong ZIP',
        message: 'Số lượng tệp trong gói ZIP vượt quá giới hạn cho phép (tối đa 200 tệp).',
      };
    case 'INVOICE_AMOUNT_OUT_OF_RANGE':
      return {
        codeLabel: 'Giá trị quá lớn',
        message:
          'Số tiền, số lượng, thuế suất hoặc tỷ giá trong tệp XML lớn bất thường, vượt quá mức hệ thống lưu được. Vui lòng kiểm tra lại tệp gốc.',
      };
    case 'INVALID_INVOICE_XML':
      return {
        codeLabel: 'XML không hợp lệ',
        message: 'Tệp XML không đúng cấu trúc hóa đơn điện tử theo chuẩn Tổng cục Thuế.',
      };
    default:
      return {
        codeLabel: item.errorCode,
        message: item.reason,
      };
  }
}
