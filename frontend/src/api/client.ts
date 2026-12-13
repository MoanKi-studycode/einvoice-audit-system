import axios, { AxiosError, AxiosHeaders, InternalAxiosRequestConfig } from 'axios';
import { notification } from 'antd';
import { createElement, type ReactNode } from 'react';
import type { RefreshResponse } from '../types';
import { describeApiError, type ApiErrorMessage } from '../utils/apiErrorTranslator';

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

function showApiErrorNotification(failure: ApiErrorMessage): void {
  const children: ReactNode[] = [createElement('div', { key: 'detail' }, failure.description)];
  if (failure.fieldErrors.length > 0) {
    children.push(
      createElement(
        'ul',
        { key: 'fields', style: { margin: '6px 0 0', paddingLeft: 18 } },
        failure.fieldErrors.map((line) => createElement('li', { key: line }, line)),
      ),
    );
  }
  if (failure.errorCode) {
    children.push(
      createElement(
        'div',
        { key: 'code', style: { marginTop: 6, fontSize: 12, color: 'rgba(0, 0, 0, 0.45)' } },
        `Mã lỗi: ${failure.errorCode}`,
      ),
    );
  }

  notification.error({
    message: failure.title,
    description: createElement('div', null, children),
    duration: 6,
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
      showApiErrorNotification(await describeApiError(error));
    }

    return Promise.reject(error);
  },
);

export async function silentRefreshSession(): Promise<string | null> {
  return refreshAccessTokenSingleFlight();
}
