import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { WoDialog } from '../work-orders/dialog';
import { PartPick } from '../parts/part-pick';
import { PickedPart } from '../parts/parts-r2-models';
import { OpAttempt, decimal, fieldErrors, messageOf } from '../parts/parts-models';
import { PURCHASING_FORMS, PartLinkView, PriceView, VendorContactView, VendorView, listOf, price } from './pur-models';
import { p4 } from '../parts/parts-r4-strings';
import { pur } from './pur-strings';

type Ask = { kind: 'contact' } | { kind: 'certificate' } | { kind: 'part' } | { kind: 'price'; link: PartLinkView } | { kind: 'deactivate' };

/**
 * scr-ven-detail (/purchasing/vendors/:id; INV-22, PUR s.4): the vendor with sections (not tabs, so every action is on the page) Overview, Contacts (Add contact, Remove), Insurance
 * (Add certificate: file, insurer, policy, effective and expiry dates; a past expiry is allowed and shows Expired), Parts and prices (Add part,
 * Make preferred: one preferred vendor per part, Record price, Remove), Prices (append-only history) and Orders (open orders). Deactivate needs
 * purchasing.administer and a reason; it is disabled with "Open orders: PO-..." while orders are open. Writes carry X-Client-Operation-Id.
 */
@Component({
  selector: 'ww-ven-detail',
  imports: [RouterLink, StateBanner, WoDialog, PartPick],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .pur-sec{margin-top:var(--ww-s5, 24px)}.pur-sec h2{font-size:1.0625rem}
    .pur-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}
    .pur-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:320px}
    .pur-facts{display:grid;grid-template-columns:repeat(auto-fill,minmax(180px,1fr));gap:var(--ww-s3)}.pur-facts dt{font-size:13px;color:var(--ww-mid)}.pur-facts dd{margin:0;font-weight:600;overflow-wrap:anywhere}
    .pur-dlg{min-width:0;max-width:100%}.pur-dlg .ww-input,.pur-dlg .ww-select,.pur-dlg .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/purchasing/vendors">{{ vs.title }}</a></li><li aria-current="page">{{ v()?.name ?? '' }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.notFound }}</h1></div></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (v(); as vv) {
      <div class="ww-pagehead">
        <div><h1 id="page-h" tabindex="-1">{{ vv.name }}</h1>
          <p class="ww-sub">{{ vv.status === 'active' ? vs.active : vs.inactive }}
            <span [class]="'ww-chip ww-chip--' + (vv.insuranceStatus === 'current' ? 'success' : vv.insuranceStatus === 'expired' ? 'danger' : 'neutral')">{{ insText(vv) }}</span></p></div>
        <div class="pur-acts">
          @if (canEdit) { <div><a class="ww-btn" [routerLink]="['/purchasing/vendors', vv.id, 'edit']">{{ s.edit }}</a></div> }
          @if (vv.status === 'active') {
            <div><button type="button" class="ww-btn ww-btn--danger" [disabled]="!canAdmin || vv.openOrders.length > 0" [attr.aria-describedby]="deactivateWhy(vv) ? 'ven-deact-why' : null"
              (click)="open({ kind: 'deactivate' })">{{ s.deactivate }}</button>
              @if (deactivateWhy(vv); as w) { <p class="pur-why" id="ven-deact-why">{{ w }}</p> }</div>
          } @else {
            <div><button type="button" class="ww-btn" [disabled]="!canAdmin || busy()" [attr.aria-describedby]="canAdmin ? null : 'ven-react-why'" (click)="reactivate()">{{ s.reactivate }}</button>
              @if (!canAdmin) { <p class="pur-why" id="ven-react-why">{{ adminWhy }}</p> }</div>
          }
        </div>
      </div>
      @if (vv.status === 'inactive') {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><h2>{{ s.inactiveBanner }}</h2>
          @if (vv.deactivationReason) { <p>{{ fmtText(s.inactiveReason, { reason: vv.deactivationReason }) }}</p> }</div></div>
      }
      @if (!canEdit && editWhy) { <p class="ww-hint">{{ editWhy }}</p> }
      @if (rowError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
          <section class="pur-sec" aria-labelledby="ven-overview-h"><h2 id="ven-overview-h">{{ s.tabs.overview }}</h2>
            <dl class="pur-facts">
              <div><dt>{{ s.terms }}</dt><dd>{{ vv.paymentTerms ?? c.dash }}</dd></div>
              @if (vv.taxId !== undefined && vv.taxId !== null) { <div><dt>{{ s.taxId }}</dt><dd>{{ vv.taxId }}</dd></div> }
              <div><dt>{{ s.notes }}</dt><dd>{{ vv.notes ?? c.dash }}</dd></div>
              <div><dt>{{ s.tabs.orders }}</dt><dd>{{ vv.openOrders.length }}</dd></div>
              <div><dt>{{ rq.title }}</dt><dd>{{ fmtText(s.openRequisitions, { n: vv.openRequisitions }) }}</dd></div>
            </dl>
          </section>
          <section class="pur-sec" aria-labelledby="ven-contacts-h"><h2 id="ven-contacts-h">{{ s.tabs.contacts }}</h2>
            @if (vv.contacts.length) {
              <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.contactsCaption }}</caption>
                <thead><tr><th scope="col">{{ s.contactName }}</th><th scope="col">{{ s.role }}</th><th scope="col">{{ s.email }}</th><th scope="col">{{ s.phone }}</th><th scope="col"><span class="ww-sr">{{ s.removeContact }}</span></th></tr></thead>
                <tbody>@for (k of vv.contacts; track k.id) {
                  <tr><td>{{ k.name }} @if (k.isPrimary) { <span class="ww-chip ww-chip--info">{{ s.primary }}</span> }</td><td>{{ k.role ?? c.dash }}</td><td>{{ k.email ?? c.dash }}</td><td>{{ k.phone ?? c.dash }}</td>
                    <td>@if (canEdit) { <div class="pur-acts"><button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(x4.editContactName, { name: k.name })" (click)="editContact(k)">{{ x4.editContact }}</button>
                      <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="fmtText(s.removeContactName, { name: k.name })" (click)="removeContact(k.id, k.name)">{{ s.removeContact }}</button></div> }</td></tr>
                }</tbody></table></div>
            } @else { <p class="ww-muted">{{ s.noContacts }}</p> }
            @if (canEdit) { <button type="button" class="ww-btn" (click)="open({ kind: 'contact' })">{{ s.addContact }}</button> }
          </section>
          <section class="pur-sec" aria-labelledby="ven-insurance-h"><h2 id="ven-insurance-h">{{ s.tabs.insurance }}</h2>
            @if (vv.certificates.length) {
              <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.certCaption }}</caption>
                <thead><tr><th scope="col">{{ s.insurer }}</th><th scope="col">{{ s.policy }}</th><th scope="col">{{ s.effective }}</th><th scope="col">{{ s.expires }}</th><th scope="col">{{ vs.status }}</th><th scope="col">{{ s.file }}</th></tr></thead>
                <tbody>@for (k of vv.certificates; track k.id) {
                  <tr><td>{{ k.insurer ?? c.dash }}</td><td>{{ k.policyNumber ?? c.dash }}</td><td>{{ k.effectiveOn ?? c.dash }}</td><td>{{ k.expiresOn }}</td>
                    <td><span [class]="'ww-chip ww-chip--' + (k.status === 'current' ? 'success' : k.status === 'expired' ? 'danger' : 'neutral')">{{ ins[k.status] ?? k.status }}</span></td>
                    <td><a [href]="certUrl(vv.id, k.id)" target="_blank" rel="noopener">{{ k.fileName || s.openCert }}</a></td></tr>
                }</tbody></table></div>
            } @else { <p class="ww-muted">{{ s.noCertificates }}</p> }
            @if (canEdit) { <button type="button" class="ww-btn" (click)="open({ kind: 'certificate' })">{{ s.addCertificate }}</button> }
          </section>
          <section class="pur-sec" aria-labelledby="ven-parts-h"><h2 id="ven-parts-h">{{ s.tabs.parts }}</h2>
            @if (vv.parts.length) {
              <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.partsCaption }}</caption>
                <thead><tr><th scope="col">{{ s.part }}</th><th scope="col">{{ s.preferred }}</th><th scope="col" class="ww-r">{{ s.lead }}</th><th scope="col" class="ww-r">{{ s.minQty }}</th>
                  <th scope="col" class="ww-r">{{ s.price }}</th><th scope="col">{{ rq.actions }}</th></tr></thead>
                <tbody>@for (l of vv.parts; track l.id) {
                  <tr><td><a class="ww-rec ww-mono" [routerLink]="['/parts', l.partId]">{{ l.partNumber }}</a> {{ l.partDescription }}</td>
                    <td>@if (l.preferred) { <span class="ww-chip ww-chip--success">{{ s.preferred }}</span> } @else { {{ c.dash }} }</td>
                    <td class="ww-r">{{ l.leadTimeDays ?? c.dash }}</td><td class="ww-r">{{ l.minOrderQty ?? c.dash }}</td>
                    <td class="ww-r ww-num">{{ money4(l.currentPriceUsd) }}@if (l.priceEffectiveOn && money4(l.currentPriceUsd)) { <span class="ww-hint"> {{ l.priceEffectiveOn }}</span> }</td>
                    <td>@if (canEdit) { <div class="pur-acts">
                      @if (!l.preferred) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="fmtText(s.makePreferredName, { part: l.partNumber })" (click)="makePreferred(l)">{{ s.makePreferred }}</button> }
                      <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(s.recordPriceName, { part: l.partNumber })" (click)="open({ kind: 'price', link: l })">{{ s.recordPrice }}</button>
                      <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="fmtText(s.removePartName, { part: l.partNumber })" (click)="removePart(l)">{{ s.removePart }}</button>
                    </div> }</td></tr>
                }</tbody></table></div>
            } @else { <p class="ww-muted">{{ s.noParts }}</p> }
            @if (canEdit && vv.status === 'active') { <button type="button" class="ww-btn" (click)="open({ kind: 'part' })">{{ s.addPart }}</button> }
          </section>
          <section class="pur-sec" aria-labelledby="ven-prices-h"><h2 id="ven-prices-h">{{ s.tabs.prices }}</h2>
            @if (prices(); as ps) {
              @if (ps.length) {
                <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.pricesCaption }}</caption>
                  <thead><tr><th scope="col">{{ s.part }}</th><th scope="col" class="ww-r">{{ s.unitPrice }}</th><th scope="col">{{ s.effectiveOn }}</th><th scope="col">{{ s.source }}</th><th scope="col">{{ s.recordedBy }}</th></tr></thead>
                  <tbody>@for (p of ps; track p.id) {
                    <tr><td class="ww-mono">{{ p.partNumber }}</td><td class="ww-r ww-num">{{ money4(p.unitPriceUsd) }}</td><td>{{ p.effectiveOn }}</td><td>{{ s.sources[p.source] ?? p.source }}</td><td>{{ p.recordedByName ?? c.dash }}</td></tr>
                  }</tbody></table></div>
              } @else { <p class="ww-muted">{{ s.noPrices }}</p> }
            } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
          </section>
          <section class="pur-sec" aria-labelledby="ven-orders-h"><h2 id="ven-orders-h">{{ s.tabs.orders }}</h2>
            @if (vv.openOrders.length) {
              <ul>@for (o of vv.openOrders; track o.id) { <li><a class="ww-rec ww-mono" [routerLink]="['/purchasing/orders', o.id]">{{ o.number }}</a> {{ poStates[o.state] ?? o.state }}</li> }</ul>
            } @else { <p class="ww-muted">{{ s.noOrders }}</p> }
          </section>

      @if (asking(); as a) {
        @switch (a.kind) {
          @case ('contact') {
            <ww-wo-dialog [heading]="editing() ? fmtText(x4.contactEditTitle, { name: editing()!.name }) : fmtText(s.contactTitle, { name: vv.name })" (dismissed)="dismiss(f.contact)">
              <form class="ww-form pur-dlg" [attr.data-ww-form]="f.contact" (submit)="$event.preventDefault(); addContact()" novalidate>
                @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                @let e = errs();
                <div class="ww-field" [class.is-invalid]="!!e['name']"><label for="vc-name">{{ s.contactName }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="vc-name" name="name" maxlength="120" [value]="fv()['name'] ?? ''" (input)="setF('name', $any($event.target).value)"
                    [attr.aria-invalid]="e['name'] ? 'true' : null" [attr.aria-describedby]="e['name'] ? 'vc-name-e' : null">
                  @if (e['name']) { <span class="ww-error" id="vc-name-e">{{ e['name'] }}</span> }</div>
                <div class="ww-field"><label for="vc-role">{{ s.role }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="vc-role" name="role" maxlength="60" [value]="fv()['role'] ?? ''" (input)="setF('role', $any($event.target).value)"></div>
                <div class="ww-field" [class.is-invalid]="!!e['email']"><label for="vc-email">{{ s.email }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="vc-email" name="email" type="email" maxlength="254" autocomplete="off" [value]="fv()['email'] ?? ''" (input)="setF('email', $any($event.target).value)"
                    [attr.aria-invalid]="e['email'] ? 'true' : null" [attr.aria-describedby]="e['email'] ? 'vc-email-e' : null">
                  @if (e['email']) { <span class="ww-error" id="vc-email-e">{{ e['email'] }}</span> }</div>
                <div class="ww-field"><label for="vc-phone">{{ s.phone }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="vc-phone" name="phone" type="tel" maxlength="40" autocomplete="off" [value]="fv()['phone'] ?? ''" (input)="setF('phone', $any($event.target).value)"></div>
                <label class="ww-check" for="vc-primary"><input type="checkbox" id="vc-primary" name="isPrimary" [checked]="flag()" (change)="flag.set($any($event.target).checked)"> {{ s.makePrimary }}</label>
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.contact)">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ editing() ? x4.saveContact : s.addContact }}</button></div>
              </form>
            </ww-wo-dialog>
          }
          @case ('certificate') {
            <ww-wo-dialog [heading]="fmtText(s.certTitle, { name: vv.name })" (dismissed)="dismiss(f.certificate)">
              <form class="ww-form pur-dlg" [attr.data-ww-form]="f.certificate" (submit)="$event.preventDefault(); addCertificate()" novalidate>
                @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                @let e = errs();
                <div class="ww-field" [class.is-invalid]="!!e['file']"><label for="vk-file">{{ s.file }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="vk-file" name="file" type="file" (change)="file.set($any($event.target).files?.[0] ?? null)"
                    [attr.aria-invalid]="e['file'] ? 'true' : null" [attr.aria-describedby]="e['file'] ? 'vk-file-e' : null">
                  @if (e['file']) { <span class="ww-error" id="vk-file-e">{{ e['file'] }}</span> }</div>
                <div class="ww-field"><label for="vk-ins">{{ s.insurer }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="vk-ins" name="insurer" maxlength="120" [value]="fv()['insurer'] ?? ''" (input)="setF('insurer', $any($event.target).value)"></div>
                <div class="ww-field"><label for="vk-pol">{{ s.policy }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="vk-pol" name="policyNumber" maxlength="60" [value]="fv()['policyNumber'] ?? ''" (input)="setF('policyNumber', $any($event.target).value)"></div>
                <div class="ww-field"><label for="vk-eff">{{ s.effective }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="vk-eff" name="effectiveOn" type="date" [value]="fv()['effectiveOn'] ?? ''" (change)="setF('effectiveOn', $any($event.target).value)"></div>
                <div class="ww-field" [class.is-invalid]="!!e['expiresOn']"><label for="vk-exp">{{ s.expires }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="vk-exp" name="expiresOn" type="date" [value]="fv()['expiresOn'] ?? ''" (change)="setF('expiresOn', $any($event.target).value)"
                    [attr.aria-invalid]="e['expiresOn'] ? 'true' : null" [attr.aria-describedby]="e['expiresOn'] ? 'vk-exp-e' : null">
                  @if (e['expiresOn']) { <span class="ww-error" id="vk-exp-e">{{ e['expiresOn'] }}</span> }</div>
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.certificate)">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.addCertificate }}</button></div>
              </form>
            </ww-wo-dialog>
          }
          @case ('part') {
            <ww-wo-dialog [heading]="fmtText(s.partTitle, { name: vv.name })" (dismissed)="dismiss(f.partLink)">
              <form class="ww-form pur-dlg" [attr.data-ww-form]="f.partLink" (submit)="$event.preventDefault(); addPart()" novalidate>
                @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                @let e = errs();
                <ww-part-pick inputId="vp-part" [label]="s.part" [required]="true" [error]="e['partId'] ?? null" (chosen)="picked.set($event)" />
                <div class="ww-field" [class.is-invalid]="!!e['leadTimeDays']"><label for="vp-lead">{{ s.lead }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input ww-num" id="vp-lead" name="leadTimeDays" inputmode="numeric" [value]="fv()['leadTimeDays'] ?? ''" (input)="setF('leadTimeDays', $any($event.target).value)"
                    [attr.aria-invalid]="e['leadTimeDays'] ? 'true' : null" [attr.aria-describedby]="e['leadTimeDays'] ? 'vp-lead-e' : null">
                  @if (e['leadTimeDays']) { <span class="ww-error" id="vp-lead-e">{{ e['leadTimeDays'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!e['minOrderQty']"><label for="vp-min">{{ s.minQty }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input ww-num" id="vp-min" name="minOrderQty" inputmode="decimal" [value]="fv()['minOrderQty'] ?? ''" (input)="setF('minOrderQty', $any($event.target).value)"
                    [attr.aria-invalid]="e['minOrderQty'] ? 'true' : null" [attr.aria-describedby]="e['minOrderQty'] ? 'vp-min-e' : null">
                  @if (e['minOrderQty']) { <span class="ww-error" id="vp-min-e">{{ e['minOrderQty'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!e['orderMultiple']"><label for="vp-mult">{{ s.multiple }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input ww-num" id="vp-mult" name="orderMultiple" inputmode="decimal" [value]="fv()['orderMultiple'] ?? ''" (input)="setF('orderMultiple', $any($event.target).value)"
                    [attr.aria-invalid]="e['orderMultiple'] ? 'true' : null" [attr.aria-describedby]="e['orderMultiple'] ? 'vp-mult-e' : null">
                  @if (e['orderMultiple']) { <span class="ww-error" id="vp-mult-e">{{ e['orderMultiple'] }}</span> }</div>
                <label class="ww-check" for="vp-pref"><input type="checkbox" id="vp-pref" name="preferred" [checked]="flag()" (change)="flag.set($any($event.target).checked)"> {{ s.preferredField }}</label>
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.partLink)">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.addPart }}</button></div>
              </form>
            </ww-wo-dialog>
          }
          @case ('price') {
            @if (a.kind === 'price') {
              <ww-wo-dialog [heading]="fmtText(s.priceTitle, { part: a.link.partNumber })" (dismissed)="dismiss(f.price)">
                <form class="ww-form pur-dlg" [attr.data-ww-form]="f.price" (submit)="$event.preventDefault(); recordPrice(a.link)" novalidate>
                  @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                  @let e = errs();
                  <div class="ww-field" [class.is-invalid]="!!e['unitPriceUsd']"><label for="vr-price">{{ s.unitPrice }} <span class="ww-req">{{ c.req }}</span></label>
                    <input class="ww-input ww-num" id="vr-price" name="unitPriceUsd" inputmode="decimal" [value]="fv()['unitPriceUsd'] ?? ''" (input)="setF('unitPriceUsd', $any($event.target).value)"
                      [attr.aria-invalid]="e['unitPriceUsd'] ? 'true' : null" [attr.aria-describedby]="e['unitPriceUsd'] ? 'vr-price-e' : null">
                    @if (e['unitPriceUsd']) { <span class="ww-error" id="vr-price-e">{{ e['unitPriceUsd'] }}</span> }</div>
                  <div class="ww-field"><label for="vr-eff">{{ s.effectiveOn }} <span class="ww-req">{{ c.opt }}</span></label>
                    <input class="ww-input" id="vr-eff" name="effectiveOn" type="date" [value]="fv()['effectiveOn'] ?? ''" (change)="setF('effectiveOn', $any($event.target).value)"></div>
                  <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.price)">{{ c.cancel }}</button>
                    <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.recordPrice }}</button></div>
                </form>
              </ww-wo-dialog>
            }
          }
          @case ('deactivate') {
            <ww-wo-dialog [heading]="fmtText(s.deactivateTitle, { name: vv.name })" [intro]="s.deactivateIntro" (dismissed)="dismiss(f.deactivate)">
              <form class="ww-form pur-dlg" [attr.data-ww-form]="f.deactivate" (submit)="$event.preventDefault(); deactivate()" novalidate>
                @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                <div class="ww-field" [class.is-invalid]="!!errs()['reason']"><label for="vd-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="vd-reason" name="reason" rows="3" maxlength="520" [value]="fv()['reason'] ?? ''" (input)="setF('reason', $any($event.target).value)"
                    [attr.aria-invalid]="errs()['reason'] ? 'true' : null" [attr.aria-describedby]="errs()['reason'] ? 'vd-reason-e' : null"></textarea>
                  @if (errs()['reason']) { <span class="ww-error" id="vd-reason-e">{{ errs()['reason'] }}</span> }</div>
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.deactivate)">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ s.deactivate }}</button></div>
              </form>
            </ww-wo-dialog>
          }
        }
      }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class VenDetail implements OnInit {
  readonly s = pur.vendor;
  readonly vs = pur.vendors;
  readonly rq = pur.requisitions;
  readonly c = pur.common;
  readonly ins = pur.insurance;
  readonly poStates = pur.poStates;
  readonly f = PURCHASING_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  /** Every vendor write is organization-wide (OnAllSites): the verb at every site. */
  readonly canEdit = this.session.canOnAllSites('purchasing.edit');
  readonly canAdmin = this.session.canOnAllSites('purchasing.administer');
  readonly adminWhy = this.session.can('purchasing.administer') ? pur.vendor.adminAllSitesWhy : pur.vendor.adminWhy;
  readonly editWhy = this.session.can('purchasing.edit') ? pur.vendor.editAllSitesWhy : null;
  private readonly attempt = new OpAttempt();

  readonly v = signal<VendorView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly prices = signal<PriceView[] | null>(null);
  readonly asking = signal<Ask | null>(null);
  readonly busy = signal(false);
  readonly rowError = signal<string | null>(null);
  readonly dlgError = signal<string | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly fv = signal<Record<string, string>>({});
  readonly flag = signal(false);
  readonly file = signal<File | null>(null);
  readonly picked = signal<PickedPart | null>(null);
  /** Run 5 R4b (K238): the contact being edited (null = a new contact). */
  readonly editing = signal<VendorContactView | null>(null);
  readonly x4 = p4.extras;

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
    this.loadPrices();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.v.set(await this.api.get<VendorView>(`/purchasing/vendors/${this.id}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  loadPrices(): void {
    void this.api.get<unknown>(`/purchasing/vendors/${this.id}/prices`).then((b) => this.prices.set(listOf<PriceView>(b)), () => this.prices.set([]));
  }

  open(a: Ask): void {
    this.errs.set({});
    this.dlgError.set(null);
    this.rowError.set(null);
    this.fv.set({});
    this.flag.set(false);
    this.file.set(null);
    this.picked.set(null);
    this.editing.set(null);
    this.asking.set(a);
  }

  editContact(k: VendorContactView): void {
    this.open({ kind: 'contact' });
    this.editing.set(k);
    this.fv.set({ name: k.name, role: k.role ?? '', email: k.email ?? '', phone: k.phone ?? '' });
    this.flag.set(k.isPrimary);
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.asking.set(null);
  }

  setF(k: string, value: string): void {
    this.fv.set({ ...this.fv(), [k]: value });
  }

  insText(v: VendorView): string {
    if (v.insuranceStatus === 'none') return this.ins['noneLong'];
    const w = this.ins[v.insuranceStatus] ?? v.insuranceStatus;
    return v.insuranceExpiresOn ? `${w}, ${fmt(this.ins['until'], { date: v.insuranceExpiresOn })}` : w;
  }

  deactivateWhy(v: VendorView): string | null {
    if (!this.canAdmin) return this.adminWhy;
    return v.openOrders.length ? fmt(this.s.openOrdersWhy, { orders: v.openOrders.map((o) => o.number).join(', ') }) : null;
  }

  /** A write answering the vendor view (or nothing: then the page reads it again). */
  private async write(key: string | null, call: (op: string) => Promise<unknown>, opBody: unknown, done: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.dlgError.set(null);
    this.rowError.set(null);
    try {
      const res = await call(this.attempt.op(opBody));
      this.attempt.done();
      if (key) this.dirty.clear(key);
      this.asking.set(null);
      this.toast.show(done);
      if (res && typeof res === 'object' && 'contacts' in (res as object)) this.v.set(res as VendorView);
      else await this.load();
      this.loadPrices();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      if (key && Object.keys(fe).length) this.errs.set(fe);
      const m = x.status === 412 ? this.c.conflict : messageOf(x, this.c.failed);
      if (key) this.dlgError.set(m);
      else this.rowError.set(m);
    } finally {
      this.busy.set(false);
    }
  }

  async addContact(): Promise<void> {
    const v = this.fv();
    if (!(v['name'] ?? '').trim()) {
      this.errs.set({ name: this.s.contactNameRequired });
      return;
    }
    const body = { name: v['name'].trim(), role: v['role']?.trim() || null, email: v['email']?.trim().toLowerCase() || null, phone: v['phone']?.trim() || null, isPrimary: this.flag(),
      notes: this.editing()?.notes ?? null };
    const ed = this.editing();
    if (ed) {
      await this.write(this.f.contact, (op) => this.op.put(`/purchasing/vendors/${this.id}/contacts/${ed.id}`, body, op), { edit: ed.id, ...body }, fmt(this.x4.contactSaved, { name: body.name }));
      return;
    }
    await this.write(this.f.contact, (op) => this.op.post(`/purchasing/vendors/${this.id}/contacts`, body, op), body, fmt(this.s.contactAdded, { name: body.name }));
  }

  async removeContact(contactId: string, name: string): Promise<void> {
    await this.write(null, (op) => this.op.post(`/purchasing/vendors/${this.id}/contacts/${contactId}/remove`, {}, op), { contactId }, fmt(this.s.contactRemoved, { name }));
  }

  async addCertificate(): Promise<void> {
    const v = this.fv();
    const e: Record<string, string> = {};
    const file = this.file();
    if (!file) e['file'] = this.s.fileRequired;
    if (!v['expiresOn']) e['expiresOn'] = this.s.expiresRequired;
    this.errs.set(e);
    if (Object.keys(e).length || !file) return;
    const fields = { insurer: v['insurer']?.trim() ?? '', policyNumber: v['policyNumber']?.trim() ?? '', effectiveOn: v['effectiveOn'] ?? '', expiresOn: v['expiresOn'] };
    await this.write(this.f.certificate, (op) => this.op.uploadWith(`/purchasing/vendors/${this.id}/certificates`, file, fields, op),
      { name: file.name, size: file.size, ...fields }, this.s.certAdded);
  }

  async addPart(): Promise<void> {
    const p = this.picked();
    const v = this.fv();
    const e: Record<string, string> = {};
    if (!p) e['partId'] = this.s.partRequired;
    const lead = (v['leadTimeDays'] ?? '').trim();
    if (lead && (!/^\d+$/.test(lead) || Number(lead) > 730)) e['leadTimeDays'] = this.s.numberBad;
    const min = decimal(v['minOrderQty'] ?? '');
    if (min === 'bad' || (typeof min === 'number' && min <= 0)) e['minOrderQty'] = this.s.qtyBad;
    const mult = decimal(v['orderMultiple'] ?? '');
    if (mult === 'bad' || (typeof mult === 'number' && mult <= 0)) e['orderMultiple'] = this.s.qtyBad;
    this.errs.set(e);
    if (Object.keys(e).length || !p) return;
    const body = { partId: p.id, leadTimeDays: lead ? Number(lead) : null, minOrderQty: min, orderMultiple: mult, purchaseUnitId: null, preferred: this.flag() };
    await this.write(this.f.partLink, (op) => this.op.post(`/purchasing/vendors/${this.id}/parts`, body, op), body, fmt(this.s.partAdded, { part: p.partNumber }));
  }

  async makePreferred(l: PartLinkView): Promise<void> {
    await this.write(null, (op) => this.op.post(`/purchasing/vendors/${this.id}/parts/${l.id}/preferred`, {}, op), { preferred: l.id },
      fmt(this.s.preferredDone, { name: this.v()?.name ?? '', part: l.partNumber }));
  }

  async removePart(l: PartLinkView): Promise<void> {
    await this.write(null, (op) => this.op.post(`/purchasing/vendors/${this.id}/parts/${l.id}/remove`, {}, op), { remove: l.id }, fmt(this.s.partRemoved, { part: l.partNumber }));
  }

  async recordPrice(l: PartLinkView): Promise<void> {
    const v = this.fv();
    const n = decimal(v['unitPriceUsd'] ?? '');
    if (n === null || n === 'bad' || n < 0) {
      this.errs.set({ unitPriceUsd: this.s.priceBad });
      return;
    }
    const body = { partId: l.partId, unitPriceUsd: n, effectiveOn: v['effectiveOn'] || null, purchaseUnitId: l.purchaseUnitId };
    await this.write(this.f.price, (op) => this.op.post(`/purchasing/vendors/${this.id}/prices`, body, op), body, fmt(this.s.priceRecorded, { part: l.partNumber }));
  }

  async deactivate(): Promise<void> {
    const reason = (this.fv()['reason'] ?? '').trim();
    if (reason.length < 3 || reason.length > 500) {
      this.errs.set({ reason: this.c.reasonRequired });
      return;
    }
    await this.write(this.f.deactivate, (op) => this.op.post(`/purchasing/vendors/${this.id}/deactivate`, { reason }, op), { deactivate: reason },
      fmt(this.s.deactivated, { name: this.v()?.name ?? '' }));
  }

  async reactivate(): Promise<void> {
    await this.write(null, (op) => this.op.post(`/purchasing/vendors/${this.id}/reactivate`, {}, op), { reactivate: this.id }, fmt(this.s.reactivated, { name: this.v()?.name ?? '' }));
  }

  certUrl = (vendorId: string, certId: string) => `/api/v1/purchasing/vendors/${vendorId}/certificates/${certId}/content`;
  money4 = (n: number | null | undefined) => price(n);
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
}
