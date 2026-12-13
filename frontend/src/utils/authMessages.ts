import axios from 'axios';
import dayjs from 'dayjs';

const SESSION_END_REASON_KEY = 'einvoice_session_end_reason';

const sessionEndMessages: Readonly<Record<string, string>> = {
  SESSION_REVOKED:
    'Phiên đăng nhập của bạn đã bị thu hồi do tài khoản vừa bị khóa, bị xóa, đổi vai trò hoặc đặt lại mật khẩu. Vui lòng đăng nhập lại.',
  REFRESH_TOKEN_REUSED:
    'Phát hiện phiên đăng nhập của bạn được sử dụng ở nơi khác. Để bảo vệ tài khoản, hệ thống đã đăng xuất tất cả các phiên. Vui lòng đăng nhập lại và đổi mật khẩu nếu bạn nghi ngờ bị lộ thông tin.',
  USER_INACTIVE: 'Tài khoản của bạn đã bị khóa hoặc không còn tồn tại. Vui lòng liên hệ quản trị viên.',
};

export interface LoginFailure {
  message: string;
  retryAt: Date | null;
}

export function rememberSessionEndReason(reasonCode: string | null): void {
  if (reasonCode && sessionEndMessages[reasonCode]) {
    sessionStorage.setItem(SESSION_END_REASON_KEY, reasonCode);
  }
}

export function consumeSessionEndMessage(): string | null {
  const code = sessionStorage.getItem(SESSION_END_REASON_KEY);
  sessionStorage.removeItem(SESSION_END_REASON_KEY);
  return code ? (sessionEndMessages[code] ?? null) : null;
}

function readRetryAfterSeconds(header: unknown): number | null {
  if (typeof header !== 'string' && typeof header !== 'number') {
    return null;
  }
  const seconds = Number(header);
  return Number.isFinite(seconds) && seconds > 0 ? seconds : null;
}

export function describeLoginFailure(error: unknown): LoginFailure {
  if (!axios.isAxiosError(error)) {
    return { message: 'Không thể đăng nhập do lỗi không xác định. Vui lòng thử lại.', retryAt: null };
  }

  const response = error.response;
  if (!response) {
    return {
      message: 'Không kết nối được tới máy chủ. Vui lòng kiểm tra kết nối mạng và thử lại.',
      retryAt: null,
    };
  }

  if (response.status === 429) {
    const retryAfter = readRetryAfterSeconds(response.headers['retry-after']);
    const retryAt = retryAfter ? dayjs().add(retryAfter, 'second').toDate() : null;
    const data: unknown = response.data;
    const errorCode =
      data && typeof data === 'object' && 'errorCode' in data ? (data as { errorCode: unknown }).errorCode : null;
    const base =
      errorCode === 'LOGIN_TEMPORARILY_LOCKED'
        ? 'Bạn đã nhập sai thông tin đăng nhập quá nhiều lần. Vì lý do an toàn, việc đăng nhập tạm thời bị khóa.'
        : 'Bạn đã gửi quá nhiều yêu cầu đăng nhập trong thời gian ngắn.';
    const when = retryAt ? ` Vui lòng thử lại sau ${dayjs(retryAt).format('HH:mm')}.` : ' Vui lòng thử lại sau ít phút.';
    return { message: `${base}${when}`, retryAt };
  }

  if (response.status === 400) {
    return { message: 'Vui lòng nhập email đúng định dạng và mật khẩu.', retryAt: null };
  }

  if (response.status === 401) {
    return { message: 'Email hoặc mật khẩu không chính xác. Vui lòng kiểm tra lại.', retryAt: null };
  }

  return { message: 'Máy chủ đang gặp sự cố, chưa thể đăng nhập. Vui lòng thử lại sau.', retryAt: null };
}
