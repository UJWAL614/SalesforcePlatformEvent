import { LightningElement } from 'lwc';

export default class ServiceRequestDynamicDemo29 extends LightningElement {

    selectedCategory = '';

    componentConstructor;

    options = [
        { label: 'Technical', value: 'Technical' },
        { label: 'Billing', value: 'Billing' },
        { label: 'Login', value: 'Login' }
    ];

    async handleCategoryChange(event){
        this.selectedCategory = event.detail.value;
        this.componentConstructor=undefined;
        try{

            if(this.selectedCategory==='Technical'){
                const module = await import('c/technicalComponent29');

                this.componentConstructor = module.default;
            }
            else  if(this.selectedCategory==='Billing'){
                const module = await import('c/billingComponent29');
                 this.componentConstructor = module.default;
            }
            else  if(this.selectedCategory==='Login'){
                const module = await import('c/loginComponent29');
                this.componentConstructor =module.default;
            }
            

        }
        catch(error){
             console.error('Component loading failed:', error);

        }
    }
}