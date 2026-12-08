// Üretim raporu.
import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { api } from '../api';
import { t } from '../i18n';
import { Loading, QueryError } from '../components';
import { WarehouseSelect, Pager } from '../warehousing';
import type { Page } from '../procurement';
interface Row {productionOrderId:string;productionOrderNumber:string;productName:string;materialProductId:string;materialName:string;quantityRequired:number;availableQuantity:number;shortageQuantity:number;sourceWarehouseId:string;sourceWarehouseName:string}
export function ManufacturingReport({shortages=false}:{shortages?:boolean}) {
 const [params,setParams]=useSearchParams();const [page,setPage]=useState(1);const [source,setSource]=useState('');const [search,setSearch]=useState('');const order=params.get('productionOrderId')??'';
 const query=new URLSearchParams({page:String(page),search});if(order)query.set('productionOrderId',order);if(source)query.set('sourceWarehouseId',source);
 const q=useQuery({queryKey:['reports',shortages?'material-shortages':'material-requirements',query.toString()],queryFn:({signal})=>api<Page<Row>>(`/reports/${shortages?'material-shortages':'material-requirements'}?${query}`,{signal})});
 return <><div className="page-heading"><div><p className="eyebrow">{t('Manufacturing')}</p><h1>{t(shortages?'Material shortages':'Material Requirements')}</h1><p>{t('Open orders only. Availability is evaluated per order and does not reserve stock.')}</p></div></div><div className="mb-5 flex flex-wrap gap-4"><Link className="text-link" to="/production-orders">{t('Production Orders')}</Link><Link className="text-link" to={shortages?'/reports/material-requirements':'/reports/material-shortages'}>{t(shortages?'Material Requirements':'Material shortages')}</Link>{order&&<button className="text-link" onClick={()=>{setParams({});setPage(1);}}>{t('Show all open orders')}</button>}</div><div className="panel mb-5 grid gap-4 md:grid-cols-2"><label className="field">{t('Search')}<input value={search} onChange={e=>{setSearch(e.target.value);setPage(1);}}/></label><WarehouseSelect value={source} onChange={v=>{setSource(v);setPage(1);}} label="Source warehouse" activeOnly={false}/></div>
 {q.isPending?<Loading/>:q.isError?<QueryError error={q.error} retry={()=>void q.refetch()} back="/production-orders"/>:<section className="panel"><div className="overflow-x-auto" role="region" aria-label={t("Table data")} tabIndex={0}><table><thead><tr>{['Production order number','Finished Good','Material','Required quantity','Available quantity','Shortage quantity','Source warehouse'].map(s=><th key={s}>{t(s)}</th>)}</tr></thead><tbody>{q.data.items.map(r=><tr key={r.productionOrderId+r.materialProductId}><td><Link className="text-link" to={`/production-orders/${r.productionOrderId}`}>{r.productionOrderNumber}</Link></td><td>{r.productName}</td><td>{r.materialName}</td><td>{r.quantityRequired}</td><td>{r.availableQuantity}</td><td className={r.shortageQuantity?'font-semibold text-amber-800':''}>{r.shortageQuantity}</td><td>{r.sourceWarehouseName}</td></tr>)}</tbody></table>{!q.data.items.length&&<p className="p-8 text-center">{t('No results for these filters.')}</p>}</div><Pager page={page} totalPages={q.data.totalPages} count={q.data.totalCount} change={setPage}/></section>}</>;
}
