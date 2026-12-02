import { provideOptimus } from '@openng/optimus-ui/config';
import Aura from '@openng/optimus-ui-themes/aura';
import { definePreset } from '@openng/optimus-ui-themes';
const TrackNetTheme=definePreset(Aura,{components:{tree:{root:{gap:'0px'},node:{padding:'1px 0',gap:'4px'},nodeToggleButton:{size:'22px'}}},semantic:{primary:{50:'{slate.50}',100:'{slate.100}',200:'{slate.200}',300:'{slate.300}',400:'{slate.400}',500:'{slate.500}',600:'{slate.600}',700:'{slate.700}',800:'{slate.800}',900:'{slate.900}',950:'{slate.950}'}}});
import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter } from '@angular/router';
import { provideHttpClient } from '@angular/common/http';
import { routes } from './app.routes';

export const appConfig: ApplicationConfig = {
  providers: [provideOptimus({zIndex:{modal:3000,overlay:2000,menu:2000,tooltip:4000},theme:{preset:TrackNetTheme,options:{darkModeSelector:false,cssLayer:{name:"optimus",order:"optimus, app"}}},translation:{chooseDate:"Відкрити календар",chooseMonth:"Вибрати місяць",chooseYear:"Вибрати рік",prevMonth:"Попередній місяць",nextMonth:"Наступний місяць",prevYear:"Попередній рік",nextYear:"Наступний рік",firstDayOfWeek:1,dayNames:["Неділя","Понеділок","Вівторок","Середа","Четвер","П’ятниця","Субота"],dayNamesShort:["Нд","Пн","Вт","Ср","Чт","Пт","Сб"],dayNamesMin:["Нд","Пн","Вт","Ср","Чт","Пт","Сб"],monthNames:["Січень","Лютий","Березень","Квітень","Травень","Червень","Липень","Серпень","Вересень","Жовтень","Листопад","Грудень"],monthNamesShort:["Січ","Лют","Бер","Кві","Тра","Чер","Лип","Сер","Вер","Жов","Лис","Гру"],today:"Сьогодні",clear:"Очистити",emptyMessage:"Нічого не знайдено.",emptyFilterMessage:"Нічого не знайдено."}}),provideBrowserGlobalErrorListeners(), provideHttpClient(), provideRouter(routes)],
};
