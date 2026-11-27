import { EyeInvisibleOutlined } from '@ant-design/icons';
import { Space, Tooltip, Typography } from 'antd';

interface MaskedFieldProps {
  value: string | null | undefined;
  emptyText?: string;
  monospace?: boolean;
}

export function MaskedField({ value, emptyText = '—', monospace = true }: MaskedFieldProps) {
  if (!value) {
    return <Typography.Text type="secondary">{emptyText}</Typography.Text>;
  }

  const isMasked = value.includes('*');
  const textStyle = monospace ? { fontFamily: 'monospace' } : undefined;

  if (!isMasked) {
    return <Typography.Text style={textStyle}>{value}</Typography.Text>;
  }

  return (
    <Tooltip title="Thông tin nhạy cảm được che theo phân quyền vai trò">
      <Space size={4}>
        <Typography.Text style={textStyle} type="secondary">
          {value}
        </Typography.Text>
        <EyeInvisibleOutlined style={{ color: '#8c8c8c', fontSize: 12 }} />
      </Space>
    </Tooltip>
  );
}
