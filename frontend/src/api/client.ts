import axios, { AxiosError, AxiosHeaders, InternalAxiosRequestConfig } from 'axios';
import { notification } from 'antd';
import type { ProblemDetails, RefreshResponse } from '../types';
import { translateProblemDetail } from '../utils/apiErrorTranslator';

declare module 'axios' {
  interface AxiosRequestConfig {
    _skipErrorNotification?: boolean;
  }
}

interface RetriableRequestConfig extends InternalAxiosRequestConfig {
  _retry?: boolean;
}

export type UnauthorizedHandler = (reasonCode: string | null) => void;

let inMemoryAccessToken: string | null = null;
let onUnauthorizedCallback: UnauthorizedHandler | null = null;
let refreshPromise: Promise<string | null> | null = null;
let lastRefreshFailureCode: string | null = null;

export function setAccessToken(token: string | null): void {
  inMemoryAccessToken = token;
}

export function getAccessToken(): string | null {
  return inMemoryAccessToken;
}

export function setUnauthorizedHandler(handler: UnauthorizedHandler | null): void {
  onUnauthorizedCallback = handler;
}

export const apiClient = axios.create({
  baseURL: '/api/v1',
  withCredentials: true,
  timeout: 30_000,
});

const refreshClient = axios.create({
  baseURL: '/api/v1',
  withCredentials: true,
  timeout: 15_000,
});

async function refreshAccessTokenSingleFlight(): Promise<string | null> {
  if (!refreshPromise) {
    refreshPromise = refreshClient
      .post<RefreshResponse>('/auth/refresh')
      .then((res) => {
        const nextToken = res.data.accessToken;
        lastRefreshFailureCode = null;
        setAccessToken(nextToken);
        return nextToken;
      })
      .catch((error: unknown) => {
        lastRefreshFailureCode = readErrorCode(error);
        setAccessToken(null);
        return null;
      })
      .finally(() => {
        refreshPromise = null;
      });
  }
  return refreshPromise;
}

apiClient.interceptors.request.use((config: InternalAxiosRequestConfig) => {
  if (inMemoryAccessToken) {
    const headers = AxiosHeaders.from(config.headers);
    headers.set('Authorization', `Bearer ${inMemoryAccessToken}`);
    config.headers = headers;
  }
  return config;
});

function readErrorCode(error: unknown): string | null {
  if (!axios.isAxiosError(error)) {
    return null;
  }
  const data: unknown = error.response?.data;
  if (data && typeof data === 'object' && 'errorCode' in data) {
    const code = (data as { errorCode: unknown }).errorCode;
    return typeof code === 'string' ? code : null;
  }
  return null;
}

async function parseProblemDetails(error: AxiosError): Promise<ProblemDetails | null> {
  const data = error.response?.data;
  if (!data) {
    return null;
  }

  if (data instanceof Blob) {
    try {
      const text = await data.text();
      const parsed = JSON.parse(text) as Partial<ProblemDetails>;
      if (parsed && typeof parsed.detail === 'string') {
        return {
          type: parsed.type ?? '',
          title: parsed.title ?? 'Lỗi hệ thống',
          status: parsed.status ?? error.response?.status ?? 500,
          detail: parsed.detail,
          errorCode: parsed.errorCode ?? 'UNKNOWN_ERROR',
          errors: parsed.errors,
        };
      }
    } catch {
      return null;
    }
  }

  if (typeof data === 'object' && 'detail' in data) {
    return data as ProblemDetails;
  }

  return null;
}

function showProblemNotification(problem: ProblemDetails | null, fallbackMessage: string): void {
  if (problem) {
    const validationSummary = problem.errors
      ? Object.entries(problem.errors)
          .map(([field, messages]) => `${field}: ${messages.join(', ')}`)
          .join(' | ')
      : '';

    const detail = translateProblemDetail(problem.errorCode, problem.detail);
    notification.error({
      message: `${problem.title} (${problem.errorCode})`,
      description: validationSummary ? `${detail} — ${validationSummary}` : detail,
      duration: 6,
    });
    return;
  }

  notification.error({
    message: 'Lỗi kết nối hoặc xử lý yêu cầu',
    description: fallbackMessage,
    duration: 5,
  });
}

apiClient.interceptors.response.use(
  (response) => response,
  async (error: AxiosError) => {
    const originalRequest = error.config as RetriableRequestConfig | undefined;
    const status = error.response?.status;
    const requestUrl = originalRequest?.url ?? '';

    const isAuthEndpoint =
      requestUrl.includes('/auth/login') ||
      requestUrl.includes('/auth/refresh') ||
      requestUrl.includes('/auth/logout');

    if (status === 401 && originalRequest && !originalRequest._retry && !isAuthEndpoint) {
      originalRequest._retry = true;
      const newToken = await refreshAccessTokenSingleFlight();

      if (newToken) {
        const headers = AxiosHeaders.from(originalRequest.headers);
        headers.set('Authorization', `Bearer ${newToken}`);
        originalRequest.headers = headers;
        return apiClient.request(originalRequest);
      }

      onUnauthorizedCallback?.(lastRefreshFailureCode ?? readErrorCode(error));
      return Promise.reject(error);
    }

    if (!originalRequest?._skipErrorNotification) {
      const problem = await parseProblemDetails(error);
      showProblemNotification(problem, error.message || 'Không thể hoàn tất yêu cầu.');
    }

    return Promise.reject(error);
  },
);

export async function silentRefreshSession(): Promise<string | null> {
  return refreshAccessTokenSingleFlight();
}
