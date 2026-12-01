import { LightningElement, api } from 'lwc';

export default class ServiceRequestReusable28 extends LightningElement {
@api title ='Confirmation';
@api message ='Are you sure?';
@api confirmLabel = 'Confirm';
@api cancelLabel = 'Cancel';

handleConfirm()
{
    this.dispatchEvent(
            new CustomEvent('confirm')
        );
}
handleCancel(){
    this.dispatchEvent(new  CustomEvent('cancel'));
}
}