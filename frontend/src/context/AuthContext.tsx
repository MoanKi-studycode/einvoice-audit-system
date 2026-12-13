import React, { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { setAccessToken, setUnauthorizedHandler, silentRefreshSession } from '../api/client';
import { authApi } from '../api/endpoints/auth';
import type { LoginRequest, UserRole } from '../types';
import { rememberSessionEndReason } from '../utils/authMessages';

export interface AuthUser {
  id: string;
  email: string;
  fullName: string;
  role: UserRole;
  companyId?: string;
}

interface AuthContextValue {
  user: AuthUser | null;
  isAuthenticated: boolean;
  isInitializing: boolean;
  canWrite: boolean;
  canAccessRawFiles: boolean;
  isAdmin: boolean;
  hasRole: (...roles: UserRole[]) => boolean;
  login: (credentials: LoginRequest) => Promise<void>;
  logout: () => Promise<void>;
}

const AuthContext = createContext<AuthContextValue | null>(null);

const USER_META_STORAGE_KEY = 'einvoice_user_meta';

function saveUserMeta(user: AuthUser | null): void {
  if (!user) {
    sessionStorage.removeItem(USER_META_STORAGE_KEY);
    return;
  }
  sessionStorage.setItem(USER_META_STORAGE_KEY, JSON.stringify({ fullName: user.fullName }));
}

function readCachedFullName(): string | null {
  try {
    const raw = sessionStorage.getItem(USER_META_STORAGE_KEY);
    if (!raw) {
      return null;
    }
    const parsed = JSON.parse(raw) as { fullName?: string };
    return typeof parsed.fullName === 'string' ? parsed.fullName : null;
  } catch {
    return null;
  }
}

export function AuthProvider({ children }: { children: React.ReactNode }) {
  const queryClient = useQueryClient();
  const [user, setUser] = useState<AuthUser | null>(null);
  const [isInitializing, setIsInitializing] = useState(true);

  const clearSession = useCallback((reasonCode: string | null = null) => {
    rememberSessionEndReason(reasonCode);
    setAccessToken(null);
    saveUserMeta(null);
    setUser(null);
    queryClient.clear();
  }, [queryClient]);

  useEffect(() => {
    setUnauthorizedHandler(clearSession);
    return () => setUnauthorizedHandler(null);
  }, [clearSession]);

  useEffect(() => {
    let active = true;
    const bootstrap = async () => {
      try {
        const refreshedToken = await silentRefreshSession();
        if (!refreshedToken || !active) {
          return;
        }

        const me = await authApi.me();
        if (!active) {
          return;
        }

        const cachedName = readCachedFullName();
        setUser({
          id: me.userId,
          companyId: me.companyId,
          email: me.email,
          fullName: cachedName || me.email,
          role: me.role,
        });
      } catch {
        if (active) {
          setAccessToken(null);
          setUser(null);
        }
      } finally {
        if (active) {
          setIsInitializing(false);
        }
      }
    };

    void bootstrap();
    return () => {
      active = false;
    };
  }, []);

  const login = useCallback(async (credentials: LoginRequest) => {
    const response = await authApi.login(credentials);
    setAccessToken(response.accessToken);
    const nextUser: AuthUser = {
      id: response.user.id,
      email: credentials.email.trim().toLowerCase(),
      fullName: response.user.fullName,
      role: response.user.role,
    };
    saveUserMeta(nextUser);
    setUser(nextUser);
  }, []);

  const logout = useCallback(async () => {
    try {
      await authApi.logout();
    } catch {
    } finally {
      clearSession(null);
    }
  }, [clearSession]);

  const hasRole = useCallback(
    (...roles: UserRole[]) => (user ? roles.includes(user.role) : false),
    [user],
  );

  const value = useMemo<AuthContextValue>(
    () => ({
      user,
      isAuthenticated: user !== null,
      isInitializing,
      canWrite: user?.role === 'ADMIN' || user?.role === 'ACCOUNTANT',
      canAccessRawFiles: user?.role === 'ADMIN' || user?.role === 'ACCOUNTANT',
      isAdmin: user?.role === 'ADMIN',
      hasRole,
      login,
      logout,
    }),
    [user, isInitializing, hasRole, login, logout],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (!ctx) {
    throw new Error('useAuth must be used inside AuthProvider');
  }
  return ctx;
}
