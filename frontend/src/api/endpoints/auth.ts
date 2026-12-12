import { apiClient } from '../client';
import type { CurrentUserMeDto, LoginRequest, LoginResponse, RefreshResponse } from '../../types';

export const authApi = {
  async login(payload: LoginRequest): Promise<LoginResponse> {
    const { data } = await apiClient.post<LoginResponse>('/auth/login', payload, {
      _skipErrorNotification: true,
    });
    return data;
  },

  async refresh(): Promise<RefreshResponse> {
    const { data } = await apiClient.post<RefreshResponse>('/auth/refresh');
    return data;
  },

  async logout(): Promise<void> {
    await apiClient.post('/auth/logout');
  },

  async me(): Promise<CurrentUserMeDto> {
    const { data } = await apiClient.get<CurrentUserMeDto>('/auth/me');
    return data;
  },
};
