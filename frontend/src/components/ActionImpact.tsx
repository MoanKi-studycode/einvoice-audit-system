import type { ReactNode } from 'react';
import { ExclamationCircleFilled } from '@ant-design/icons';
import { Alert, Space, Typography } from 'antd';

export const DANGER_COLOR = '#cf1322';

export function DangerModalTitle({ children }: { children: ReactNode }) {
  return (
    <Space>
      <ExclamationCircleFilled style={{ color: DANGER_COLOR }} />
      <span style={{ color: DANGER_COLOR }}>{children}</span>
    </Space>
  );
}

interface ActionImpactProps {
  target: ReactNode;
  consequences: ReactNode[];
  tone: 'danger' | 'safe';
}

export function ActionImpact({ target, consequences, tone }: ActionImpactProps) {
  return (
    <Space direction="vertical" size="small" style={{ width: '100%' }}>
      <div>
        <Typography.Text type="secondary">Đối tượng áp dụng: </Typography.Text>
        <Typography.Text strong>{target}</Typography.Text>
      </div>
      <Alert
        type={tone === 'danger' ? 'error' : 'info'}
        showIcon
        message={tone === 'danger' ? 'Hệ quả của thao tác này' : 'Sau khi xác nhận'}
        description={
          <ul style={{ margin: 0, paddingInlineStart: 18 }}>
            {consequences.map((item, index) => (
              <li key={index}>{item}</li>
            ))}
          </ul>
        }
      />
    </Space>
  );
}
