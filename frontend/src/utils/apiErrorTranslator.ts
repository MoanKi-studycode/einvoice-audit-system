import axios from 'axios';
import type { ProblemDetails } from '../types';
import { MAX_UPLOAD_REQUEST_MB } from './uploadLimits';

type ProblemTranslation = string | ((problem: ProblemDetails) => string);

export interface ApiErrorMessage {
  title: string;
  description: string;
  errorCode: string | null;
  fieldErrors: string[];
}

const keepServerDetail = (problem: ProblemDetails): string => problem.detail;

export const payloadTooLargeDetail = `Tổng dung lượng các tệp trong một lần gửi vượt quá ${MAX_UPLOAD_REQUEST_MB} MB. Vui lòng chia nhỏ lô tải lên thành nhiều lần, mỗi lần không quá ${MAX_UPLOAD_REQUEST_MB} MB.`;

export const problemDetailTranslations: Readonly<Record<string, ProblemTranslation>> = {
  AUDIT_RUN_CONFLICT:
    'Một lượt kiểm tra khác của hóa đơn này vừa được lưu cùng lúc. Vui lòng tải lại hóa đơn và thử lại nếu cần.',
  BUCKET_NOT_FOUND:
    'Kho lưu trữ tệp chưa sẵn sàng nên không thể lưu hoặc đọc tệp. Vui lòng liên hệ quản trị viên hệ thống.',
  CANNOT_DEACTIVATE_SELF: 'Bạn không thể tự khóa tài khoản quản trị của chính mình.',
  CANNOT_DELETE_SELF: 'Bạn không thể tự xóa tài khoản quản trị của chính mình.',
  CANNOT_DEMOTE_SELF: 'Bạn không thể tự gỡ quyền Quản trị viên khỏi tài khoản của chính mình.',
  COMPANY_NOT_FOUND: 'Không tìm thấy hồ sơ công ty. Vui lòng liên hệ quản trị viên.',
  DIRECTION_MISMATCH: keepServerDetail,
  DUPLICATE_EMAIL: 'Email này đã được dùng cho một tài khoản khác.',
  DUPLICATE_INVOICE:
    'Hóa đơn có cùng MST người bán, ký hiệu mẫu số, ký hiệu và số hóa đơn đã tồn tại trong hệ thống.',
  EMAIL_CREDENTIAL_KEY_NOT_CONFIGURED:
    'Máy chủ chưa được cấu hình khóa mã hóa EMAIL_CREDENTIAL_KEY nên chưa thể lưu mật khẩu hộp thư. Vui lòng liên hệ quản trị viên hệ thống.',
  EMAIL_IMAP_AUTH_FAILED:
    'Máy chủ mail từ chối đăng nhập. Kiểm tra lại tên đăng nhập và mật khẩu; với Gmail cần bật xác minh 2 bước và dùng Mật khẩu ứng dụng.',
  EMAIL_IMAP_CERTIFICATE_INVALID:
    'Chứng thư bảo mật (TLS) của máy chủ mail không hợp lệ hoặc không khớp tên máy chủ nên hệ thống không kết nối.',
  EMAIL_IMAP_CONNECT_FAILED:
    'Không kết nối được tới máy chủ mail. Kiểm tra tên máy chủ, cổng (thường là 993) và kết nối mạng.',
  EMAIL_IMAP_FOLDER_NOT_FOUND:
    'Không tìm thấy thư mục đã khai báo trong hộp thư. Kiểm tra lại tên thư mục (mặc định INBOX).',
  EMAIL_IMAP_HOST_NOT_ALLOWED:
    'Máy chủ mail trỏ tới địa chỉ mạng nội bộ nên bị chặn. Nếu đây là mail server nội bộ của công ty, quản trị viên hệ thống cần bật EMAIL_SYNC_ALLOW_PRIVATE_HOSTS.',
  EMAIL_MESSAGE_TOO_COMPLEX:
    'Thư có cấu trúc lồng nhau quá sâu (nhiều lớp chuyển tiếp/đính kèm) nên hệ thống không đọc để đảm bảo an toàn.',
  EMAIL_MESSAGE_TOO_LARGE:
    'Thư vượt quá dung lượng tối đa cho phép (EMAIL_SYNC_MAX_MESSAGE_MB) nên không được tải về. Vui lòng tải tệp hóa đơn lên thủ công.',
  EMAIL_MESSAGE_UNREADABLE: 'Không đọc được nội dung thư (định dạng MIME bị hỏng).',
  EMAIL_SYNC_ALREADY_RUNNING:
    'Hộp thư này đang có một lượt đồng bộ chờ chạy hoặc đang chạy. Vui lòng đợi lượt đó hoàn tất.',
  EMAIL_SYNC_IMPORT_FAILED:
    'Có lỗi tạm thời khi nạp tệp từ thư. Hệ thống sẽ tự thử lại thư này ở lượt đồng bộ sau (tối đa 3 lần).',
  EMAIL_SYNC_INTERRUPTED:
    'Lượt đồng bộ bị gián đoạn (máy chủ khởi động lại hoặc mất kết nối). Các thư chưa xử lý sẽ được lấy ở lượt sau.',
  EMAIL_SYNC_LOG_NOT_FOUND: 'Không tìm thấy lượt đồng bộ này.',
  EMAIL_SYNC_NOT_CONFIGURED:
    'Chưa cấu hình hộp thư nhận hóa đơn. Quản trị viên cần khai báo hộp thư tại mục Đồng bộ email.',
  EMAIL_SYNC_PASSWORD_REENTRY_REQUIRED:
    'Mật khẩu hộp thư đã lưu không còn giải mã được (khóa mã hóa đã đổi hoặc dữ liệu bị sao chép). Vui lòng nhập lại mật khẩu.',
  EMAIL_SYNC_PASSWORD_REQUIRED:
    'Vui lòng nhập mật khẩu hộp thư. Khi tạo mới hoặc đổi máy chủ, cổng hay tên đăng nhập, hệ thống bắt buộc nhập lại mật khẩu.',
  EMAIL_TOO_MANY_ATTACHMENTS:
    'Thư có quá nhiều tệp hóa đơn đính kèm (tối đa 50 tệp mỗi thư). Vui lòng tải các tệp lên thủ công theo từng lô.',
  DUPLICATE_INVOICE_FILE: 'Tệp này đã được đính kèm vào hóa đơn.',
  EMPTY_FILE: 'Tệp tải lên rỗng (0 byte). Vui lòng kiểm tra lại tệp.',
  EMPTY_GDT_ZIP: 'Gói ZIP tải từ cổng Thuế không chứa tệp XML hóa đơn hợp lệ nào.',
  EVIDENCE_PACK_XML_REQUIRED:
    'Hóa đơn chưa có tệp XML gốc nên chưa xuất được hồ sơ chứng cứ. Vui lòng đính kèm tệp XML rồi thử lại.',
  FILE_NOT_FOUND: 'Không tìm thấy tệp gốc của hóa đơn trong kho lưu trữ.',
  FILE_TOO_LARGE: 'Tệp vượt quá dung lượng tối đa cho phép của một tệp. Vui lòng kiểm tra lại tệp.',
  FILE_PROCESSING_FAILED:
    'Hệ thống không xử lý hoặc không lưu được tệp này. Vui lòng kiểm tra lại tệp và tải lên lại riêng tệp này.',
  FORBIDDEN: 'Bạn không có quyền thực hiện thao tác này. Vui lòng liên hệ quản trị viên nếu cần cấp quyền.',
  INTERNAL_SERVER_ERROR:
    'Máy chủ gặp lỗi không mong muốn khi xử lý yêu cầu. Vui lòng thử lại sau hoặc liên hệ quản trị viên.',
  INVALID_CREDENTIALS: 'Email hoặc mật khẩu không chính xác. Vui lòng kiểm tra lại.',
  INVALID_DATE_RANGE: 'Khoảng thời gian không hợp lệ: ngày bắt đầu phải trước hoặc trùng ngày kết thúc.',
  INVALID_DIRECTION: 'Chiều hóa đơn không hợp lệ. Vui lòng chọn Hóa đơn Đầu vào hoặc Hóa đơn Đầu ra.',
  INVALID_GDT_EXCEL:
    'Không đọc được tệp Excel tải từ cổng Thuế. Vui lòng kiểm tra tệp có đúng định dạng .xlsx và không bị hỏng.',
  INVALID_GDT_EXCEL_HEADERS:
    'Tệp Excel thiếu các cột bắt buộc của cổng Thuế (MST người bán, Ký hiệu hóa đơn, Số hóa đơn). Vui lòng dùng đúng tệp xuất từ cổng Thuế.',
  INVALID_INVOICE_XML: 'Tệp XML không đúng cấu trúc hóa đơn điện tử theo quy định (thiếu thẻ bắt buộc).',
  INVALID_MAGIC_BYTES:
    'Nội dung tệp không khớp với định dạng cho phép (.xml, .pdf, .zip, .xlsx). Tệp có thể đã bị đổi đuôi hoặc bị hỏng.',
  INVALID_PERIOD: 'Kỳ đối chiếu không hợp lệ: vui lòng chọn đủ từ ngày và đến ngày, từ ngày không được sau đến ngày.',
  INVALID_REFRESH_TOKEN: 'Phiên đăng nhập đã hết hạn hoặc bị thu hồi. Vui lòng đăng nhập lại.',
  INVALID_REQUEST_FORMAT: 'Dữ liệu gửi lên sai định dạng. Vui lòng kiểm tra lại các trường đã nhập.',
  INVALID_XML_FORMAT: 'Tệp XML bị lỗi cú pháp hoặc rỗng nên không thể đọc được.',
  INVALID_ZIP_ARCHIVE:
    'Gói ZIP bị hỏng hoặc dùng kiểu nén không được hỗ trợ nên không đọc được. Vui lòng nén lại bằng định dạng ZIP thông thường.',
  INVOICES_NOT_FOUND: 'Không tìm thấy hóa đơn nào còn hiệu lực trong danh sách đã chọn.',
  INVOICE_AMOUNT_OUT_OF_RANGE:
    'Số tiền, số lượng, thuế suất hoặc tỷ giá trong tệp XML lớn bất thường, vượt quá mức hệ thống lưu được. Vui lòng kiểm tra lại tệp gốc.',
  INVOICE_KEY_MISMATCH:
    'Tệp XML đính kèm thuộc về một hóa đơn khác (MST, ký hiệu hoặc số hóa đơn không khớp với hóa đơn đang chọn).',
  INVOICE_NOT_DELETED: 'Hóa đơn đang ở trạng thái hoạt động, không cần khôi phục.',
  INVOICE_NOT_FOUND: 'Không tìm thấy hóa đơn hoặc hóa đơn đã bị xóa.',
  LOGIN_TEMPORARILY_LOCKED: keepServerDetail,
  METHOD_NOT_ALLOWED: 'Máy chủ không hỗ trợ thao tác này. Vui lòng tải lại trang và thử lại.',
  MISSING_DELETE_REASON: 'Vui lòng nhập lý do xóa.',
  NOT_FOUND: 'Không tìm thấy dữ liệu yêu cầu hoặc dữ liệu đã bị xóa.',
  NO_FILES_PROVIDED: 'Chưa có tệp nào được chọn để tải lên.',
  PAYLOAD_TOO_LARGE: payloadTooLargeDetail,
  PAYMENT_CONFIRMATION_CONFLICT:
    'Người khác vừa cập nhật chứng từ thanh toán của hóa đơn này cùng lúc. Vui lòng tải lại trang và thử lại nếu cần.',
  PAYMENT_CONFIRMATION_INVOICE_NOT_FOUND:
    'Có hóa đơn không tồn tại, đã bị xóa hoặc không thuộc công ty của bạn nên chưa lưu xác nhận nào. Vui lòng tải lại danh sách và chọn lại.',
  PAYMENT_CONFIRMATION_OUTPUT_INVOICE:
    'Chỉ xác nhận chứng từ thanh toán cho hóa đơn mua vào. Vui lòng bỏ các hóa đơn bán ra khỏi danh sách đã chọn.',
  PAYMENT_DATE_IN_FUTURE:
    'Ngày thanh toán không được sau ngày hôm nay (giờ Việt Nam).',
  REPORT_FORMAT_REQUIRES_UNMASKED_DATA:
    'Bảng kê theo thuế suất và bảng kê chi tiết dòng hàng cần mã số thuế đầy đủ. Tài khoản Chủ doanh nghiệp đang bị che dữ liệu nên chỉ xuất được bảng kê tiêu chuẩn.',
  PDF_UNREADABLE:
    'Tệp PDF bị hỏng hoặc không phải là tài liệu PDF thật nên không mở được. Vui lòng lấy lại tệp gốc và tải lên lại.',
  RATE_LIMITED: keepServerDetail,
  REFERENCED_RECORD_NOT_FOUND:
    'Không thể lưu vì bản ghi liên quan (hóa đơn, công ty hoặc người dùng) không tồn tại hoặc đã bị xóa. Vui lòng tải lại trang và kiểm tra lại.',
  REFRESH_TOKEN_MISSING: 'Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.',
  REFRESH_TOKEN_REUSED:
    'Phiên đăng nhập bị sử dụng ở nơi khác nên đã bị thu hồi toàn bộ. Vui lòng đăng nhập lại.',
  REQUEST_REJECTED: 'Máy chủ từ chối yêu cầu. Vui lòng tải lại trang và thử lại.',
  SESSION_NOT_FOUND: 'Không tìm thấy phiên đối chiếu hoặc phiên đã bị xóa.',
  SESSION_REVOKED:
    'Phiên đăng nhập đã bị thu hồi do tài khoản bị khóa, bị xóa hoặc thay đổi quyền. Vui lòng đăng nhập lại.',
  STORED_FILE_HASH_MISMATCH:
    'Tệp gốc trong kho lưu trữ không còn khớp mã băm ghi lúc tải lên, nên hệ thống không xuất hồ sơ chứng cứ. Vui lòng báo quản trị viên kiểm tra.',
  UNAUTHORIZED: 'Bạn chưa đăng nhập hoặc phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.',
  UNIQUE_CONSTRAINT_VIOLATION: 'Dữ liệu bị trùng với một bản ghi đã có trong hệ thống.',
  UNSUPPORTED_MEDIA_TYPE: 'Dữ liệu gửi lên không đúng định dạng máy chủ hỗ trợ. Vui lòng tải lại trang và thử lại.',
  UNSUPPORTED_RECONCILIATION_FORMAT: 'Chỉ hỗ trợ tệp Excel (.xlsx) hoặc gói ZIP XML tải từ cổng Thuế.',
  UPLOAD_BATCH_TOO_LARGE:
    'Tổng dung lượng sau giải nén của tất cả tệp và gói ZIP trong lần tải lên vượt giới hạn an toàn. Toàn bộ lô đã bị từ chối, hãy chia nhỏ thành nhiều lần tải lên.',
  UPLOAD_BATCH_TOO_MANY_FILES:
    'Tổng số tệp (kể cả các tệp bên trong gói ZIP) của lần tải lên vượt giới hạn cho phép. Toàn bộ lô đã bị từ chối, hãy chia nhỏ thành nhiều lần tải lên.',
  USER_INACTIVE: 'Tài khoản đã bị khóa hoặc không còn tồn tại. Vui lòng liên hệ quản trị viên.',
  USER_NOT_FOUND: 'Không tìm thấy người dùng hoặc người dùng đã bị xóa.',
  VALIDATION_ERROR: 'Dữ liệu nhập chưa hợp lệ. Vui lòng kiểm tra lại các trường bên dưới.',
  XML_ALREADY_ATTACHED: 'Hóa đơn này đã có tệp XML gốc đính kèm.',
  XML_DTD_PROHIBITED:
    'Tệp XML chứa khai báo DOCTYPE/ENTITY bị cấm vì lý do an toàn (chống tấn công XXE và XML bomb).',
  XML_FILE_REQUIRED: 'Chỉ được đính kèm tệp XML hóa đơn điện tử hợp lệ.',
  XML_REQUIRED_FOR_RETRY: 'Hóa đơn chưa có tệp XML gốc nên không thể chạy lại kiểm tra.',
  ZIP_BOMB_DETECTED:
    'Gói ZIP có dung lượng sau giải nén vượt giới hạn an toàn (nghi ngờ ZIP bomb) nên đã bị từ chối.',
  ZIP_PASSWORD_PROTECTED: 'Gói ZIP có đặt mật khẩu nên không đọc được. Vui lòng nén lại không đặt mật khẩu.',
  ZIP_SLIP_DETECTED:
    'Gói ZIP chứa đường dẫn tệp không an toàn (nghi ngờ tấn công Zip Slip) nên đã bị từ chối.',
  ZIP_TOO_MANY_ENTRIES: 'Gói ZIP chứa quá nhiều tệp bên trong. Vui lòng chia nhỏ gói ZIP.',
};

const statusTitles: Readonly<Record<number, string>> = {
  400: 'Yêu cầu không hợp lệ',
  401: 'Phiên đăng nhập không hợp lệ',
  403: 'Không có quyền truy cập',
  404: 'Không tìm thấy dữ liệu',
  409: 'Dữ liệu bị trùng hoặc xung đột',
  413: 'Dung lượng tải lên quá lớn',
  415: 'Định dạng tệp không được hỗ trợ',
  422: 'Dữ liệu không thể xử lý',
  429: 'Thao tác quá nhanh',
  500: 'Lỗi máy chủ',
  502: 'Máy chủ tạm thời không phản hồi',
  503: 'Hệ thống đang bảo trì hoặc quá tải',
  504: 'Máy chủ phản hồi quá hạn',
};

const statusDetails: Readonly<Record<number, string>> = {
  400: 'Yêu cầu chưa hợp lệ. Vui lòng kiểm tra lại dữ liệu đã nhập.',
  401: 'Bạn chưa đăng nhập hoặc phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.',
  403: 'Bạn không có quyền thực hiện thao tác này.',
  404: 'Không tìm thấy dữ liệu yêu cầu hoặc dữ liệu đã bị xóa.',
  409: 'Dữ liệu bị trùng hoặc vừa được người khác thay đổi. Vui lòng tải lại trang và thử lại.',
  413: payloadTooLargeDetail,
  415: 'Định dạng dữ liệu gửi lên không được hỗ trợ.',
  422: 'Máy chủ không thể xử lý dữ liệu đã gửi. Vui lòng kiểm tra lại.',
  429: 'Bạn thao tác quá nhanh. Vui lòng chờ một lát rồi thử lại.',
  500: 'Máy chủ gặp lỗi không mong muốn. Vui lòng thử lại sau hoặc liên hệ quản trị viên.',
  502: 'Không kết nối được tới máy chủ xử lý. Vui lòng thử lại sau ít phút.',
  503: 'Hệ thống tạm thời không phục vụ được. Vui lòng thử lại sau ít phút.',
  504: 'Máy chủ xử lý quá lâu nên yêu cầu bị ngắt. Nếu đang tải lên lô lớn, hãy chia nhỏ lô và thử lại.',
};

const fieldLabels: Readonly<Record<string, string>> = {
  email: 'Email',
  password: 'Mật khẩu',
  fullname: 'Họ tên',
  role: 'Vai trò',
  reason: 'Lý do',
  invoiceids: 'Danh sách hóa đơn',
  name: 'Tên công ty',
  taxcode: 'MST công ty',
  legacytaxcode: 'MST cũ',
  settings: 'Cấu hình công ty',
  'settings.roundingtolerance': 'Sai số làm tròn',
  'settings.pricespikethresholdpct': 'Ngưỡng biến động giá',
  'settings.certexpiryalertdays': 'Mốc cảnh báo hết hạn chứng thư số',
  sellertaxcode: 'MST người bán',
  sellername: 'Tên người bán',
  templatecode: 'Ký hiệu mẫu số',
  serialcode: 'Ký hiệu hóa đơn',
  invoicenumber: 'Số hóa đơn',
  totalamount: 'Tổng tiền thanh toán',
  lookupcode: 'Mã tra cứu',
  direction: 'Chiều hóa đơn',
  periodfrom: 'Từ ngày',
  periodto: 'Đến ngày',
  fromdate: 'Từ ngày',
  todate: 'Đến ngày',
  request: 'Dữ liệu gửi lên',
  host: 'Máy chủ IMAP',
  port: 'Cổng',
  username: 'Tên đăng nhập',
  folder: 'Thư mục',
  syncfromdate: 'Lấy thư từ ngày',
  intervalminutes: 'Chu kỳ đồng bộ',
};

export function problemTitle(status: number): string {
  if (statusTitles[status]) {
    return statusTitles[status];
  }
  return status >= 500 ? 'Lỗi máy chủ' : 'Không thể hoàn tất yêu cầu';
}

function statusDetail(status: number): string {
  if (statusDetails[status]) {
    return statusDetails[status];
  }
  return status >= 500 ? statusDetails[500] : 'Không thể hoàn tất yêu cầu. Vui lòng thử lại.';
}

export function translateFieldName(field: string): string {
  const normalized = field.replace(/^\$\.?/, '').toLowerCase();
  return fieldLabels[normalized] ?? fieldLabels[normalized.replace(/\[\d+\]$/, '')] ?? field;
}

export function hasProblemTranslation(errorCode: string): boolean {
  return Object.prototype.hasOwnProperty.call(problemDetailTranslations, errorCode);
}

export function translateErrorCode(errorCode: string): string {
  const translation = problemDetailTranslations[errorCode];
  return typeof translation === 'string' ? translation : errorCode;
}

export function translateProblemDetail(problem: ProblemDetails): string {
  const translation = problemDetailTranslations[problem.errorCode];
  if (translation === undefined) {
    return statusDetail(problem.status);
  }
  return typeof translation === 'string' ? translation : translation(problem);
}

export function describeProblem(problem: ProblemDetails): ApiErrorMessage {
  const fieldErrors = problem.errors
    ? Object.entries(problem.errors).map(
        ([field, messages]) => `${translateFieldName(field)}: ${messages.join('; ')}`,
      )
    : [];

  return {
    title: problemTitle(problem.status),
    description: translateProblemDetail(problem),
    errorCode: problem.errorCode || null,
    fieldErrors,
  };
}

export function describeHttpFailure(status: number | undefined, isTimeout: boolean): ApiErrorMessage {
  if (status !== undefined) {
    return {
      title: problemTitle(status),
      description: statusDetail(status),
      errorCode: status === 413 ? 'PAYLOAD_TOO_LARGE' : `HTTP_${status}`,
      fieldErrors: [],
    };
  }

  if (isTimeout) {
    return {
      title: 'Hết thời gian chờ phản hồi',
      description:
        'Máy chủ chưa phản hồi trong thời gian cho phép. Nếu đang tải lên lô lớn, hãy chia nhỏ lô và thử lại.',
      errorCode: 'TIMEOUT',
      fieldErrors: [],
    };
  }

  return {
    title: 'Không kết nối được tới máy chủ',
    description:
      'Không nhận được phản hồi từ máy chủ. Vui lòng kiểm tra kết nối mạng; nếu đang tải lên lô lớn, kết nối có thể đã bị ngắt do vượt giới hạn dung lượng.',
    errorCode: 'NETWORK_ERROR',
    fieldErrors: [],
  };
}

function toProblemDetails(value: unknown, fallbackStatus: number): ProblemDetails | null {
  if (!value || typeof value !== 'object') {
    return null;
  }
  const candidate = value as Partial<ProblemDetails>;
  if (typeof candidate.errorCode !== 'string' && typeof candidate.detail !== 'string') {
    return null;
  }
  return {
    type: typeof candidate.type === 'string' ? candidate.type : '',
    title: typeof candidate.title === 'string' ? candidate.title : '',
    status: typeof candidate.status === 'number' ? candidate.status : fallbackStatus,
    detail: typeof candidate.detail === 'string' ? candidate.detail : '',
    errorCode: typeof candidate.errorCode === 'string' ? candidate.errorCode : '',
    errors: candidate.errors,
  };
}

function parseJson(text: string): unknown {
  try {
    return JSON.parse(text) as unknown;
  } catch {
    return null;
  }
}

export async function readProblemDetails(data: unknown, fallbackStatus: number): Promise<ProblemDetails | null> {
  if (data instanceof Blob) {
    return toProblemDetails(parseJson(await data.text()), fallbackStatus);
  }
  if (typeof data === 'string') {
    return toProblemDetails(parseJson(data), fallbackStatus);
  }
  return toProblemDetails(data, fallbackStatus);
}

export async function describeApiError(error: unknown): Promise<ApiErrorMessage> {
  if (!axios.isAxiosError(error)) {
    return {
      title: 'Không thể hoàn tất yêu cầu',
      description: error instanceof Error && error.message ? error.message : 'Đã xảy ra lỗi không xác định.',
      errorCode: null,
      fieldErrors: [],
    };
  }

  const status = error.response?.status;
  if (status === undefined) {
    return describeHttpFailure(undefined, error.code === 'ECONNABORTED' || error.code === 'ETIMEDOUT');
  }

  const problem = await readProblemDetails(error.response?.data, status);
  return problem ? describeProblem(problem) : describeHttpFailure(status, false);
}
