import { useState } from 'react';
import type { ChangeRow } from '../api';
import { ChangeFeed, ErrorAlert, Loading, Panel, categoryLabel, changeCategories } from '../components/common';
import { useApi } from '../hooks';

export function Changes() {
  const [category, setCategory] = useState('');
  const { data, error } = useApi<ChangeRow[]>(`changes${category ? `?category=${encodeURIComponent(category)}` : ''}`);
  return <><div className="page-header"><div><h1>Changes</h1><p>Hardware, Windows, network and software changes reported by computers.</p></div></div>
    <ErrorAlert message={error} /><Panel><div className="toolbar"><select value={category} onChange={e => setCategory(e.target.value)}><option value="">All categories</option>{changeCategories.map(c => <option key={c} value={c}>{categoryLabel(c)}</option>)}</select></div>
      {!data ? <Loading /> : <ChangeFeed changes={data} />}</Panel></>;
}

