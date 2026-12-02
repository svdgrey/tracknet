import { Component, DestroyRef, computed, effect, inject, signal, viewChild } from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { AutoComplete } from '@openng/optimus-ui/autocomplete';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Subscription, timeout } from 'rxjs';
import { AuthService } from '../auth/auth.service';
import { SearchTag, TagSearchService } from './tag-search.service';

@Component({selector:'app-tag-search', imports:[ReactiveFormsModule,AutoComplete], templateUrl:'./tag-search.html', styleUrl:'./tag-search.scss'})
export class TagSearch {
  readonly control = new FormControl<(SearchTag|string)[]>([], {nonNullable:true});
  readonly search = inject(TagSearchService);
  readonly autocomplete = viewChild(AutoComplete);
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  readonly suggestions = signal<SearchTag[]>([]);
  readonly error = signal('');
  readonly allowed = computed(() => ['map','vehicles'].some(key => (this.auth.user()?.rights[key] as {view?:boolean}|undefined)?.view === true));
  readonly label = (tag: SearchTag | string): string => typeof tag === 'string' ? (this.search.tags().find(t=>t.value===tag)?.display ?? tag) : tag.display;
  private request?: Subscription;
  private version = 0;
  constructor() {
    this.control.valueChanges.pipe(takeUntilDestroyed()).subscribe(values=>this.changed(values));
    effect(() => { if(this.allowed())this.control.enable({emitEvent:false});else { this.control.disable({emitEvent:false}); this.cancel(); this.search.tags.set([]); this.control.setValue([], {emitEvent:false}); } });
    inject(DestroyRef).onDestroy(() => this.cancel());
  }
  cancel(): void { ++this.version; this.request?.unsubscribe(); if(this.autocomplete()) this.autocomplete()!.loading=false; this.suggestions.set([]); }
  draft(): void { this.cancel(); this.error.set(''); }
  complete(query: string): void {
    this.cancel(); const q=query.trim(), version=this.version;
    if(!q || !this.allowed() || this.autocomplete()!.multiInputEl?.nativeElement.value.trim() !== q) return;
    this.request=this.http.get<SearchTag[]>('/api/catalog/search',{params:{q}}).pipe(timeout(10000)).subscribe({
      next: tags=>{if(version===this.version){this.autocomplete()!.loading=true;this.suggestions.set(tags.filter(t=>!this.search.tags().some(s=>s.value.toLocaleLowerCase()===t.value.toLocaleLowerCase())));}},
      error:(error:HttpErrorResponse)=>{if(version!==this.version)return;this.autocomplete()!.loading=false;this.suggestions.set([]);this.error.set([401,403].includes(error.status)?'Пошук більше недоступний.':'Підказки недоступні. Можна додати власний тег.');this.autocomplete()!.hide();}
    });
  }
  changed(values: (SearchTag|string)[]): void {
    const known=[...this.search.tags(),...this.suggestions()];
    this.search.tags.set([]);
    for(const tag of values ?? [])this.search.add(typeof tag==='string'?(known.find(s=>s.value===tag) ?? {value:tag,display:tag}):tag);
  }
  key(event:KeyboardEvent):void {
    if(event.key==='Escape')this.cancel();
    // Optimus UI owns suggestion navigation and selection; free text is also a valid legacy tag.
    if(event.key==='Enter' && this.autocomplete()!.focusedOptionIndex() < 0){
      const input=event.target as HTMLInputElement,value=input.value.trim();
      if(value && this.allowed()){
        this.search.add({value,display:value});
        this.autocomplete()!.updateModel([...this.search.tags()]);
        input.value='';this.cancel();this.autocomplete()!.hide();
      }
      event.preventDefault();
    }
  }
}
