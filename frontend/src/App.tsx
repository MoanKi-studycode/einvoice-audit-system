import { lazy, Suspense } from 'react';
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { AppLayout } from './components/AppLayout';
import { ProtectedRoute } from './components/ProtectedRoute';
import { PageLoading } from './components/PageLoading';
import { AuthProvider } from './context/AuthContext';

const AuditLogsPage = lazy(() => import('./features/admin/AuditLogsPage').then((module) => ({ default: module.AuditLogsPage })));
const EmailSyncHistoryPage = lazy(() => import('./features/emailSync/EmailSyncHistoryPage').then((module) => ({ default: module.EmailSyncHistoryPage })));
const EmailSyncPage = lazy(() => import('./features/admin/EmailSyncPage').then((module) => ({ default: module.EmailSyncPage })));
const CompanySettingsPage = lazy(() => import('./features/admin/CompanySettingsPage').then((module) => ({ default: module.CompanySettingsPage })));
const UsersPage = lazy(() => import('./features/admin/UsersPage').then((module) => ({ default: module.UsersPage })));
const LoginPage = lazy(() => import('./features/auth/LoginPage').then((module) => ({ default: module.LoginPage })));
const InvoiceDetailPage = lazy(() => import('./features/invoices/InvoiceDetailPage').then((module) => ({ default: module.InvoiceDetailPage })));
const InvoiceListPage = lazy(() => import('./features/invoices/InvoiceListPage').then((module) => ({ default: module.InvoiceListPage })));
const ReconciliationPage = lazy(() => import('./features/reconciliation/ReconciliationPage').then((module) => ({ default: module.ReconciliationPage })));
const DashboardReportPage = lazy(() => import('./features/reports/DashboardReportPage').then((module) => ({ default: module.DashboardReportPage })));
const VatEstimatePage = lazy(() => import('./features/reports/VatEstimatePage').then((module) => ({ default: module.VatEstimatePage })));
const TaxRiskRadarPage = lazy(() => import('./features/reports/TaxRiskRadarPage').then((module) => ({ default: module.TaxRiskRadarPage })));
const UploadDropzonePage = lazy(() => import('./features/upload/UploadDropzonePage').then((module) => ({ default: module.UploadDropzonePage })));

export function App() {
  return (
    <BrowserRouter>
      <AuthProvider>
        <Routes>
          <Route
            path="/login"
            element={
              <Suspense fallback={<PageLoading />}>
                <LoginPage />
              </Suspense>
            }
          />

          <Route
            element={
              <ProtectedRoute>
                <AppLayout />
              </ProtectedRoute>
            }
          >
            <Route path="/" element={<Navigate to="/reports" replace />} />
            <Route path="/reports" element={<DashboardReportPage />} />
            <Route path="/risk-radar" element={<TaxRiskRadarPage />} />
            <Route path="/vat-estimate" element={<VatEstimatePage />} />
            <Route path="/invoices" element={<InvoiceListPage />} />
            <Route path="/invoices/:id" element={<InvoiceDetailPage />} />

            <Route
              path="/upload"
              element={
                <ProtectedRoute allowedRoles={['ADMIN', 'ACCOUNTANT']}>
                  <UploadDropzonePage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/email-sync"
              element={
                <ProtectedRoute allowedRoles={['ADMIN', 'ACCOUNTANT']}>
                  <EmailSyncHistoryPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/reconciliation"
              element={
                <ProtectedRoute allowedRoles={['ADMIN', 'ACCOUNTANT', 'OWNER']}>
                  <ReconciliationPage />
                </ProtectedRoute>
              }
            />

            <Route
              path="/admin/company"
              element={
                <ProtectedRoute allowedRoles={['ADMIN']}>
                  <CompanySettingsPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/admin/users"
              element={
                <ProtectedRoute allowedRoles={['ADMIN']}>
                  <UsersPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/admin/email-sync"
              element={
                <ProtectedRoute allowedRoles={['ADMIN']}>
                  <EmailSyncPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/admin/audit-logs"
              element={
                <ProtectedRoute allowedRoles={['ADMIN']}>
                  <AuditLogsPage />
                </ProtectedRoute>
              }
            />
          </Route>

          <Route path="*" element={<Navigate to="/reports" replace />} />
        </Routes>
      </AuthProvider>
    </BrowserRouter>
  );
}

export default App;
